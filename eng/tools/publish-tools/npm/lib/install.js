#! /usr/bin/env node

const extract = require('extract-zip');
const { HttpsProxyAgent } = require('https-proxy-agent');
const https = require('https');
const version = require('../package.json').version;
const consolidatedBuildId = "4.0." + require('../package.json').consolidatedBuildId;
const { styleText } = require('util');
const path = require('path');
const fs = require('fs');
const { rimrafSync } = require('rimraf');
const ProgressBar = require('progress');
const os = require('os');

// util.styleText is built in on every supported Node version, so error output
// doesn't depend on an ESM-only color package that require() can't load as CJS.
// styleText only honors `stream` and NO_COLOR/FORCE_COLOR from Node 22.8.0, so
// decide on color here to get the same behavior across the whole engines range.
function stderrHasColors() {
    const stream = process.stderr;
    if (stream.isTTY && typeof stream.hasColors === 'function') {
        // Honors NO_COLOR, NODE_DISABLE_COLORS, FORCE_COLOR and TERM.
        return stream.hasColors();
    }
    const force = process.env.FORCE_COLOR;
    return force !== undefined && force !== '0' && force !== 'false';
}

function logError(message) {
    const text = String(message);
    console.error(stderrHasColors() ? styleText('red', text, { validateStream: false }) : text);
}

function getPath() {
    const bin = path.resolve(path.join(path.dirname(__filename), '..', 'bin'));
    if (fs.existsSync(bin)) {
        rimrafSync(bin);
    }
    return bin
}

let platform = '';

if (os.platform() === 'win32') {
    if (os.arch() === 'arm64') {
        platform = 'win-arm64';
    } else {
        platform = 'win-x64';
    }
} else if (os.platform() === 'darwin') {
    if (os.arch() === 'arm64') {
        platform = 'osx-arm64';
    } else {
        platform = 'osx-x64';
    }
} else if (os.platform() === 'linux') {
    if (os.arch() === 'arm64') {
        platform = 'linux-arm64';
    } else {
        platform = 'linux-x64';
    }
} else {
    throw Error('platform ' + os.platform() + ' isn\'t supported');
}

const fileName = 'Azure.Functions.Cli.' + platform + '.' + version + '.zip';
const endpoint = 'https://cdn.functions.azure.com/public/' + consolidatedBuildId + '/' + fileName;

console.log('attempting to GET %j', endpoint);
const endpointUrl = new URL(endpoint);
const options = {
    protocol: endpointUrl.protocol,
    hostname: endpointUrl.hostname,
    port: endpointUrl.port,
    path: endpointUrl.pathname + endpointUrl.search
};

// npm config preceed system environment
// https://github.com/npm/npm/blob/19397ad523434656af3d3765e80e22d7e6305f48/lib/config/reg-client.js#L7-L8
// https://github.com/request/request/blob/b12a6245d9acdb1e13c6486d427801e123fdafae/lib/getProxyFromURI.js#L66-L71

const proxy = process.env.npm_config_https_proxy ||
            process.env.npm_config_proxy ||
            process.env.HTTPS_PROXY ||
            process.env.https_proxy ||
            process.env.HTTP_PROXY ||
            process.env.http_proxy;

const telemetryInfo = os.EOL
    + 'Telemetry' + os.EOL
    + '---------' + os.EOL
    + 'The Azure Functions Core tools collect usage data in order to help us improve your experience. ' + os.EOL
    + 'The data is anonymous and doesn\'t include any user specific or personal information. The data is collected by Microsoft.' + os.EOL
    + os.EOL
    + 'You can opt-out of telemetry by setting the FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT environment variable to \'1\' or \'true\' using your favorite shell.' + os.EOL

if (proxy) {
    console.log('using proxy server %j', proxy);
    options.agent = new HttpsProxyAgent(proxy);
}

https.get(options, response => {
    const bar = new ProgressBar('[:bar] Downloading Azure Functions Core Tools', {
        total: Number(response.headers['content-length']),
        width: 18
    });

    if (response.statusCode === 200) {
        const installPath = getPath();
        const downloadPath = installPath + '/' + fileName;
        response.on('data', data => bar.tick(data.length));
        if (!fs.existsSync(installPath)) {
            fs.mkdirSync(installPath);
        }
        const file = fs.createWriteStream(downloadPath);
        response.pipe(file);
        file.on('finish', function() {
            file.close(() => {
                extract(file.path, {
                    dir: installPath
                }).then(() => {
                    try {
                        fs.closeSync(fs.openSync(`${installPath}/telemetryDefaultOn.sentinel`, 'w'));
                        console.log(telemetryInfo);
                        fs.unlinkSync(downloadPath);
                    }
                    catch (err) {
                        // That's alright.
                    }

                    const platform = os.platform();
                    const arch = os.arch();

                    if (platform === 'linux' || platform === 'darwin') {
                        fs.chmodSync(`${installPath}/func`, 0o755);

                        // inproc is not packaged in the linux-arm64 builds, so skip setting permissions for that platform
                        if (!(platform === 'linux' && arch === 'arm64')) {
                            fs.chmodSync(`${installPath}/in-proc8/func`, 0o755);
                            fs.chmodSync(`${installPath}/in-proc6/func`, 0o755);
                        }
                    }
                }).catch(err => {
                    logError('Error extracting zip file: ' + err.message);
                    process.exit(1);
                });
            });
        });
    } else {
        logError('Error downloading zip file from ' + endpoint);
        logError('Expected: 200, Actual: ' + response.statusCode);
        process.exit(1);
    }
})
.on('error', err => {
    logError(err);
    process.exit(1);
});
