const fs = require('fs');
const path = require('path');
const { pipeline } = require('stream/promises');
const { promisify } = require('util');
const yauzl = require('yauzl');

const S_IFMT = 0o170000;
const S_IFDIR = 0o040000;
const S_IFLNK = 0o120000;

function readEntry(zipfile) {
    return new Promise((resolve, reject) => {
        const settle = (callback, value) => {
            zipfile.off('entry', onEntry);
            zipfile.off('end', onEnd);
            zipfile.off('error', onError);
            callback(value);
        };
        const onEntry = entry => settle(resolve, entry);
        const onEnd = () => settle(resolve, null);
        const onError = err => settle(reject, err);
        zipfile.on('entry', onEntry);
        zipfile.on('end', onEnd);
        zipfile.on('error', onError);
        zipfile.readEntry();
    });
}

function describe(entry) {
    const mode = (entry.externalFileAttributes >>> 16) & 0xFFFF;
    const type = mode & S_IFMT;
    if (type === S_IFLNK) {
        return { kind: 'symlink', mode };
    }
    const isDosDirectory = (entry.versionMadeBy >> 8) === 0 && entry.externalFileAttributes === 16;
    if (type === S_IFDIR || entry.fileName.endsWith('/') || isDosDirectory) {
        return { kind: 'directory', mode };
    }
    return { kind: 'file', mode };
}

function destinationOf(root, fileName) {
    const destination = path.resolve(root, fileName);
    const relative = path.relative(root, destination);
    if (relative.split(path.sep)[0] === '..' || path.isAbsolute(relative)) {
        throw new Error(`Refusing to extract "${fileName}": it resolves outside ${root}`);
    }
    return destination;
}

async function extract(zipPath, dir) {
    fs.mkdirSync(dir, { recursive: true });
    const root = fs.realpathSync(dir);
    const zipfile = await promisify(yauzl.open)(zipPath, { lazyEntries: true, autoClose: false });
    const openReadStream = promisify(zipfile.openReadStream.bind(zipfile));

    try {
        for (let entry = await readEntry(zipfile); entry; entry = await readEntry(zipfile)) {
            if (entry.fileName.startsWith('__MACOSX/')) {
                continue;
            }
            const { kind, mode } = describe(entry);
            if (kind === 'symlink') {
                throw new Error(`Refusing to extract "${entry.fileName}": symbolic links are not supported`);
            }
            const destination = destinationOf(root, entry.fileName);
            if (kind === 'directory') {
                fs.mkdirSync(destination, { recursive: true, mode: (mode & 0o777) || 0o755 });
                continue;
            }
            fs.mkdirSync(path.dirname(destination), { recursive: true });
            await pipeline(
                await openReadStream(entry),
                fs.createWriteStream(destination, { mode: (mode & 0o777) || 0o644 })
            );
        }
    } finally {
        zipfile.close();
    }
}

module.exports = extract;
