const fs = require('node:fs/promises');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { createHash, randomUUID } = require('node:crypto');
const vscode = require('vscode');
const formats = require('./formats.json');

const byExtension = new Map(formats.map(format => ['.' + format.extension, format]));
const excludes = '**/{bin,obj,.git,node_modules,.vs}/**';
const cn = /^zh(?:-|$)/i.test(vscode.env.language);
const label = (en, zh) => cn ? zh : en;
const formatFor = file => byExtension.get(path.extname(file).toLowerCase());
const samePath = (one, two) => path.resolve(one).toLowerCase() === path.resolve(two).toLowerCase();
const sourceHash = source => createHash('sha256').update(source.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n')).digest('hex');

async function exists(file) {
    try { await fs.access(file); return true; }
    catch (error) { if (error.code === 'ENOENT') return false; throw error; }
}

async function isModProject(file) {
    if (path.extname(file).toLowerCase() !== '.csproj') return false;
    const content = (await fs.readFile(file, 'utf8')).replace(/<!--[\s\S]*?-->/g, '');
    return /<Import\b[^>]*\bProject\s*=\s*(['"])[^'"]*CradleMod\.targets\1/i.test(content);
}

async function findProject(location) {
    if (!location || location.scheme !== 'file') return undefined;
    const info = await fs.stat(location.fsPath).catch(error => {
        if (error.code !== 'ENOENT') throw error;
    });
    if (info?.isFile() && await isModProject(location.fsPath)) return location.fsPath;
    for (let dir = info?.isDirectory() ? location.fsPath : path.dirname(location.fsPath);;) {
        const projects = (await fs.readdir(dir, { withFileTypes: true }))
            .filter(entry => entry.isFile() && path.extname(entry.name).toLowerCase() === '.csproj');
        const mods = [];
        for (const entry of projects) {
            const candidate = path.join(dir, entry.name);
            if (await isModProject(candidate)) mods.push(candidate);
        }
        if (mods.length > 1) {
            if (location.fsPath === dir) return undefined;
            throw new Error(label('Select the mod .csproj in the Explorer. Multiple mod projects share this folder.',
                '此目录有多个模组项目，请在资源管理器中选择对应的 .csproj。'));
        }
        if (mods.length === 1) return mods[0];
        if (projects.length > 0 || dir === path.dirname(dir)) return undefined;
        dir = path.dirname(dir);
    }
}

async function pickProject(location) {
    const project = await findProject(location ?? vscode.window.activeTextEditor?.document.uri);
    if (project) return project;
    const candidates = await vscode.workspace.findFiles('**/*.csproj', excludes);
    const items = [];
    for (const file of candidates) {
        if (await isModProject(file.fsPath)) {
            items.push({ label: path.basename(file.fsPath), description: vscode.workspace.asRelativePath(file), file });
        }
    }
    if (items.length === 0) throw new Error(label('Open a folder containing a CradleLoader mod project.', '请打开包含 CradleLoader 模组项目的文件夹。'));
    if (items.length === 1) return items[0].file.fsPath;
    const chosen = await vscode.window.showQuickPick(items, { placeHolder: label('Choose a mod project', '选择模组项目') });
    return chosen?.file.fsPath;
}

async function projectNamespace(project) {
    const text = (await fs.readFile(project, 'utf8')).replace(/<!--[\s\S]*?-->/g, '');
    const rootNamespace = [...text.matchAll(/<RootNamespace>\s*([\p{L}\p{N}_.]+)\s*<\/RootNamespace>/gu)].at(-1)?.[1];
    return rootNamespace ?? path.basename(project, path.extname(project)).replace(/[^a-zA-Z0-9_.]/g, '_');
}

function itemNamespace(root, project, item) {
    const relative = path.relative(path.dirname(project), path.dirname(item));
    const parts = relative.split(path.sep).filter(part => part && part !== '..')
        .map(part => part.replace(/[^\p{L}\p{N}_]/gu, '_').replace(/^\d/, '_$&'));
    return [root, ...parts].filter(Boolean).join('.');
}

async function projectFiles(project) {
    const results = [];
    const base = path.dirname(project);
    async function collect(directory) {
        for (const entry of await fs.readdir(directory, { withFileTypes: true })) {
            const file = path.join(directory, entry.name);
            if (entry.isFile() && formatFor(file)) results.push(file);
            if (entry.isDirectory() && !entry.name.startsWith('.') && !['bin', 'obj', 'node_modules'].includes(entry.name.toLowerCase())) {
                const nested = (await fs.readdir(file)).some(name => path.extname(name).toLowerCase() === '.csproj');
                if (!nested) await collect(file);
            }
        }
    }
    await collect(base);
    return results.sort();
}

function replaceTokens(template, tokens) {
    return template.replace(/\$(\w+)\$/g, (match, key) => Object.hasOwn(tokens, key) ? tokens[key] : match);
}

function xml(value) {
    return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

async function createFiles(files) {
    for (const [file] of files) {
        if (await exists(file)) throw new Error(label('File already exists: ', '文件已存在：') + file);
    }
    const created = [];
    try {
        for (const [file, content] of files) {
            const handle = await fs.open(file, 'wx');
            created.push(file);
            try { await handle.writeFile(content, 'utf8'); }
            finally { await handle.close(); }
        }
    } catch (error) {
        await Promise.allSettled(created.map(file => fs.unlink(file)));
        throw error;
    }
}

async function atomicWrite(file, content) {
    const temporary = file + '.' + randomUUID() + '.tmp';
    try {
        await fs.writeFile(temporary, content, { encoding: 'utf8', flag: 'wx' });
        await fs.rename(temporary, file);
    } finally {
        await fs.unlink(temporary).catch(error => { if (error.code !== 'ENOENT') throw error; });
    }
}

function dotnet(args, { cwd, project, input, onOutput, signal } = {}) {
    const binary = vscode.workspace.getConfiguration('cradleToolkit', project ? vscode.Uri.file(project) : undefined)
        .get('dotnetPath', 'dotnet');
    return new Promise((resolve, reject) => {
        const child = spawn(binary, args, {
            cwd, signal, windowsHide: true,
            env: { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' }
        });
        let stdout = '', stderr = '';
        child.stdout.setEncoding('utf8').on('data', text => {
            if (onOutput) onOutput(text);
            else stdout += text;
        });
        child.stderr.setEncoding('utf8').on('data', text => {
            if (onOutput) onOutput(text);
            else stderr += text;
        });
        child.on('error', error => reject(error.code === 'ENOENT'
            ? new Error(label('dotnet was not found. Install the .NET SDK or set cradleToolkit.dotnetPath.',
                '找不到 dotnet。请安装 .NET SDK，或设置 cradleToolkit.dotnetPath。')) : error));
        child.on('close', code => code === 0 ? resolve(stdout)
            : reject(new Error(stderr.trim() || label('dotnet failed. See the CradleToolkit Output panel.', 'dotnet 执行失败，请查看 CradleToolkit 输出。'))));
        child.stdin.on('error', error => { if (error.code !== 'EPIPE' && error.code !== 'EINVAL') reject(error); });
        child.stdin.end(input);
    });
}

module.exports = {
    formats, formatFor, findProject, pickProject, projectFiles, projectNamespace,
    cn, label, exists, samePath, sourceHash, xml, replaceTokens, createFiles, atomicWrite, dotnet, itemNamespace
};
