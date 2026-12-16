const { test, beforeEach, afterEach } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('fs');
const os = require('os');
const path = require('path');
const extract = require('../lib/extract');

const MADE_BY_UNIX = 3 << 8;
const MADE_BY_DOS = 0;
const isWindows = process.platform === 'win32';

const CRC_TABLE = Array.from({ length: 256 }, (_, n) => {
    let c = n;
    for (let k = 0; k < 8; k++) {
        c = c & 1 ? 0xEDB88320 ^ (c >>> 1) : c >>> 1;
    }
    return c >>> 0;
});

function crc32(buffer) {
    let crc = 0xFFFFFFFF;
    for (const byte of buffer) {
        crc = CRC_TABLE[(crc ^ byte) & 0xFF] ^ (crc >>> 8);
    }
    return (crc ^ 0xFFFFFFFF) >>> 0;
}

// Writes an uncompressed zip. Built by hand rather than with a zip library so the
// tests can produce entries a well-behaved archiver refuses to write: "../" paths
// and symbolic links.
// entries: [{ name, data?, mode?, madeBy?, attributes? }]
function writeZip(zipPath, entries) {
    const locals = [];
    const centrals = [];
    let offset = 0;

    for (const entry of entries) {
        const name = Buffer.from(entry.name, 'utf8');
        const data = Buffer.from(entry.data ?? '');
        const crc = crc32(data);
        const madeBy = entry.madeBy ?? MADE_BY_UNIX;
        const attributes = entry.attributes ?? (((entry.mode ?? 0) << 16) >>> 0);

        const local = Buffer.alloc(30);
        local.writeUInt32LE(0x04034b50, 0);
        local.writeUInt16LE(20, 4);        // version needed to extract
        local.writeUInt16LE(0x0800, 6);    // flags: file name is UTF-8
        local.writeUInt16LE(0, 8);         // method: stored
        local.writeUInt16LE(0, 10);        // modification time
        local.writeUInt16LE(0x21, 12);     // modification date: 1980-01-01
        local.writeUInt32LE(crc, 14);
        local.writeUInt32LE(data.length, 18);
        local.writeUInt32LE(data.length, 22);
        local.writeUInt16LE(name.length, 26);
        local.writeUInt16LE(0, 28);        // extra field length
        locals.push(local, name, data);

        const central = Buffer.alloc(46);
        central.writeUInt32LE(0x02014b50, 0);
        central.writeUInt16LE(madeBy | 20, 4);
        central.writeUInt16LE(20, 6);
        central.writeUInt16LE(0x0800, 8);
        central.writeUInt16LE(0, 10);
        central.writeUInt16LE(0, 12);
        central.writeUInt16LE(0x21, 14);
        central.writeUInt32LE(crc, 16);
        central.writeUInt32LE(data.length, 20);
        central.writeUInt32LE(data.length, 24);
        central.writeUInt16LE(name.length, 28);
        central.writeUInt16LE(0, 30);      // extra field length
        central.writeUInt16LE(0, 32);      // comment length
        central.writeUInt16LE(0, 34);      // disk number start
        central.writeUInt16LE(0, 36);      // internal attributes
        central.writeUInt32LE(attributes, 38);
        central.writeUInt32LE(offset, 42);
        centrals.push(central, name);

        offset += local.length + name.length + data.length;
    }

    const centralDirectory = Buffer.concat(centrals);
    const end = Buffer.alloc(22);
    end.writeUInt32LE(0x06054b50, 0);
    end.writeUInt16LE(0, 4);
    end.writeUInt16LE(0, 6);
    end.writeUInt16LE(entries.length, 8);
    end.writeUInt16LE(entries.length, 10);
    end.writeUInt32LE(centralDirectory.length, 12);
    end.writeUInt32LE(offset, 16);
    end.writeUInt16LE(0, 20);

    fs.writeFileSync(zipPath, Buffer.concat([...locals, centralDirectory, end]));
}

function permissions(file) {
    return fs.statSync(file).mode & 0o777;
}

let work;
let zipPath;
let dest;

beforeEach(() => {
    work = fs.mkdtempSync(path.join(os.tmpdir(), 'func-extract-test-'));
    zipPath = path.join(work, 'archive.zip');
    dest = path.join(work, 'out');
});

afterEach(() => {
    fs.rmSync(work, { recursive: true, force: true });
});

test('extracts files and directories with their contents', async () => {
    writeZip(zipPath, [
        { name: 'func', data: '#!/bin/sh\necho func\n', mode: 0o100755 },
        { name: 'in-proc8/', mode: 0o040755 },
        { name: 'in-proc8/func.dll', data: 'dll', mode: 0o100644 },
        { name: 'nested/deeper/settings.json', data: '{}', mode: 0o100644 },
    ]);

    await extract(zipPath, dest);

    assert.equal(fs.readFileSync(path.join(dest, 'func'), 'utf8'), '#!/bin/sh\necho func\n');
    assert.equal(fs.readFileSync(path.join(dest, 'in-proc8', 'func.dll'), 'utf8'), 'dll');
    assert.equal(fs.readFileSync(path.join(dest, 'nested', 'deeper', 'settings.json'), 'utf8'), '{}');
    assert.ok(fs.statSync(path.join(dest, 'in-proc8')).isDirectory());
});

test('creates the destination directory when it does not exist', async () => {
    writeZip(zipPath, [{ name: 'a.txt', data: 'a', mode: 0o100644 }]);
    const missing = path.join(dest, 'does', 'not', 'exist');

    await extract(zipPath, missing);

    assert.equal(fs.readFileSync(path.join(missing, 'a.txt'), 'utf8'), 'a');
});

test('keeps the Unix permissions stored in the archive', { skip: isWindows && 'Windows has no Unix modes' }, async () => {
    writeZip(zipPath, [
        { name: 'func', data: 'x', mode: 0o100755 },
        { name: 'readme.txt', data: 'x', mode: 0o100644 },
    ]);

    await extract(zipPath, dest);

    assert.equal(permissions(path.join(dest, 'func')), 0o755);
    assert.equal(permissions(path.join(dest, 'readme.txt')), 0o644);
});

test('handles archives made on Windows (no Unix modes, DOS directory attribute)', async () => {
    writeZip(zipPath, [
        { name: 'tools', madeBy: MADE_BY_DOS, attributes: 0x10 },
        { name: 'tools/func.exe', data: 'exe', madeBy: MADE_BY_DOS, attributes: 0x20 },
    ]);

    await extract(zipPath, dest);

    assert.ok(fs.statSync(path.join(dest, 'tools')).isDirectory());
    assert.equal(fs.readFileSync(path.join(dest, 'tools', 'func.exe'), 'utf8'), 'exe');
    if (!isWindows) {
        assert.equal(permissions(path.join(dest, 'tools', 'func.exe')), 0o644);
    }
});

test('skips __MACOSX metadata entries', async () => {
    writeZip(zipPath, [
        { name: '__MACOSX/', mode: 0o040755 },
        { name: '__MACOSX/._func', data: 'resource fork', mode: 0o100644 },
        { name: 'func', data: 'x', mode: 0o100755 },
    ]);

    await extract(zipPath, dest);

    assert.deepEqual(fs.readdirSync(dest), ['func']);
});

test('refuses entries that point outside the destination', async () => {
    writeZip(zipPath, [{ name: '../escaped.txt', data: 'pwned', mode: 0o100644 }]);

    await assert.rejects(extract(zipPath, dest));

    assert.ok(!fs.existsSync(path.join(work, 'escaped.txt')));
});

test('refuses absolute entry paths', async () => {
    const target = path.join(work, 'absolute.txt').replace(/\\/g, '/');
    writeZip(zipPath, [{ name: target, data: 'pwned', mode: 0o100644 }]);

    await assert.rejects(extract(zipPath, dest));

    assert.ok(!fs.existsSync(target));
});

test('refuses symbolic links', async () => {
    writeZip(zipPath, [{ name: 'link', data: '/etc/passwd', mode: 0o120777 }]);

    await assert.rejects(extract(zipPath, dest), /symbolic links are not supported/);

    assert.ok(!fs.existsSync(path.join(dest, 'link')));
});

test('stops at a symbolic link without writing the entries after it', async () => {
    writeZip(zipPath, [
        { name: 'before.txt', data: 'ok', mode: 0o100644 },
        { name: 'escape', data: '..', mode: 0o120777 },
        { name: 'escape/after.txt', data: 'pwned', mode: 0o100644 },
    ]);

    await assert.rejects(extract(zipPath, dest), /symbolic links are not supported/);

    assert.ok(fs.existsSync(path.join(dest, 'before.txt')));
    assert.ok(!fs.existsSync(path.join(dest, 'escape')));
    assert.ok(!fs.existsSync(path.join(work, 'after.txt')));
});

test('rejects a file that is not a zip archive', async () => {
    fs.writeFileSync(zipPath, 'this is not a zip file');

    await assert.rejects(extract(zipPath, dest));
});
