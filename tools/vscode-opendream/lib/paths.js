'use strict';
// Where the OpenDream programs are: a built checkout or a release folder.
const fs = require('fs');
const path = require('path');

const exe = process.platform === 'win32' ? '.exe' : '';

const LAYOUTS = [
    // Built checkout (dotnet build OpenDream.slnx)
    { server: 'bin/Content.Server/OpenDreamServer', client: 'bin/Content.Client/OpenDreamClient', compiler: 'bin/DMCompiler/DMCompiler', source: 'OpenDream.slnx' },
    // Release folder: server/ and client/ side by side
    { server: 'server/OpenDreamServer', client: 'client/OpenDreamClient', compiler: 'server/DMCompiler' },
    // A server or client folder of a release given alone
    { server: 'OpenDreamServer', client: '../client/OpenDreamClient', compiler: 'DMCompiler' },
];

/** {server, client, compiler, source} absolute paths, or throws with what is missing */
function resolve(root) {
    if (!root)
        throw new Error('Set "opendreamDebug.path" to an OpenDream build or release folder.');
    for (const l of LAYOUTS) {
        const server = path.resolve(root, l.server + exe);
        if (!fs.existsSync(server))
            continue;
        const client = path.resolve(root, l.client + exe);
        const compiler = path.resolve(root, l.compiler + exe);
        const source = l.source && fs.existsSync(path.join(root, l.source)) ? path.resolve(root) : null;
        return { server, client: fs.existsSync(client) ? client : null, compiler: fs.existsSync(compiler) ? compiler : null, source };
    }
    throw new Error(`No OpenDreamServer${exe} under ${root} (looked in bin/Content.Server, server/ and the folder itself).`);
}

/** The .dme to use: given (relative to folder or absolute), else the first in the folder */
function findDme(folder, given) {
    if (given)
        return path.resolve(folder, given);
    const dmes = fs.readdirSync(folder).filter(f => f.toLowerCase().endsWith('.dme')).sort();
    if (!dmes.length)
        throw new Error(`No .dme in ${folder}; set "dme" in the launch configuration.`);
    return path.join(folder, dmes[0]);
}

function jsonOf(dme) {
    return dme.replace(/\.dme$/i, '.json');
}

module.exports = { resolve, findDme, jsonOf };
