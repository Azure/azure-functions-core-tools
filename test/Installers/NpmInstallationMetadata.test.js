const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { test } = require('node:test');

const {
    installationMetadataFile,
    writeInstallationMetadata
} = require('../../eng/tools/publish-tools/npm/lib/installation-metadata');

const expectedMetadata = '{"schemaVersion":1,"updatePolicy":"external"}\n';

function createInstallDirectory(t) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'func-npm-metadata-'));
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    const installPath = path.join(root, 'bin');
    fs.mkdirSync(installPath);
    return { root, installPath, metadataPath: path.join(installPath, installationMetadataFile) };
}

test('writes external installation metadata without leaving temporary files', t => {
    const { installPath, metadataPath } = createInstallDirectory(t);

    writeInstallationMetadata(installPath);

    assert.equal(fs.readFileSync(metadataPath, 'utf8'), expectedMetadata);
    assert.deepEqual(fs.readdirSync(installPath), [installationMetadataFile]);
    if (process.platform !== 'win32') {
        assert.equal(fs.statSync(metadataPath).mode & 0o777, 0o644);
    }
});

test('replaces existing installation metadata', t => {
    const { installPath, metadataPath } = createInstallDirectory(t);
    fs.writeFileSync(metadataPath, '{"schemaVersion":1,"updatePolicy":"in-place"}\n');

    writeInstallationMetadata(installPath);

    assert.equal(fs.readFileSync(metadataPath, 'utf8'), expectedMetadata);
    assert.deepEqual(fs.readdirSync(installPath), [installationMetadataFile]);
});

test('rejects a directory at the metadata path', t => {
    const { installPath, metadataPath } = createInstallDirectory(t);
    fs.mkdirSync(metadataPath);

    assert.throws(() => writeInstallationMetadata(installPath), /is a directory/);
    assert.deepEqual(fs.readdirSync(installPath), [installationMetadataFile]);
    assert.ok(fs.statSync(metadataPath).isDirectory());
});

test('does not follow a link at the metadata path', t => {
    const { root, installPath, metadataPath } = createInstallDirectory(t);
    const targetPath = path.join(root, 'target.json');
    fs.writeFileSync(targetPath, 'original');
    try {
        fs.symlinkSync(targetPath, metadataPath, 'file');
    } catch (error) {
        if (error.code === 'EPERM') {
            t.skip('Creating symbolic links requires elevated privileges or Developer Mode.');
            return;
        }

        throw error;
    }

    assert.throws(() => writeInstallationMetadata(installPath), /is a link or reparse point/);
    assert.equal(fs.readFileSync(targetPath, 'utf8'), 'original');
    assert.deepEqual(fs.readdirSync(installPath), [installationMetadataFile]);
});
