const crypto = require('crypto');
const fs = require('fs');
const path = require('path');

const installationMetadataFile = 'func.installation.json';
const installationMetadata = {
    schemaVersion: 1,
    updatePolicy: 'external'
};

function tryLstat(filePath) {
    try {
        return fs.lstatSync(filePath);
    } catch (error) {
        if (error.code === 'ENOENT') {
            return undefined;
        }

        throw error;
    }
}

// npm owns updates for this installation, so the CLI must not replace itself in place.
function writeInstallationMetadata(installPath) {
    const metadataPath = path.join(installPath, installationMetadataFile);
    const tempPath = path.join(installPath, `.${installationMetadataFile}.tmp.${crypto.randomUUID().replace(/-/g, '')}`);

    try {
        const metadataItem = tryLstat(metadataPath);
        if (metadataItem?.isSymbolicLink()) {
            throw new Error(`Cannot write installation metadata because ${metadataPath} is a link or reparse point.`);
        }
        if (metadataItem?.isDirectory()) {
            throw new Error(`Cannot write installation metadata because ${metadataPath} is a directory.`);
        }

        fs.writeFileSync(tempPath, `${JSON.stringify(installationMetadata)}\n`, { encoding: 'utf8', flag: 'wx', mode: 0o644 });
        if (process.platform !== 'win32') {
            fs.chmodSync(tempPath, 0o644);
        }

        fs.renameSync(tempPath, metadataPath);
    } finally {
        try {
            fs.rmSync(tempPath, { force: true });
        } catch {
            // Temporary-file cleanup must not mask the publication result.
        }
    }
}

module.exports = { installationMetadataFile, writeInstallationMetadata };
