const fs = require('node:fs');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const meta = require('../package.json');
const formats = require('../src/formats.json');

const extension = path.resolve(__dirname, '..');
const repo = path.dirname(extension);
const runtime = path.join(extension, 'runtime');
const dist = path.join(extension, 'dist');

function run(binary, args, cwd) {
    const result = spawnSync(binary, args, {
        cwd, stdio: 'inherit', windowsHide: true,
        env: { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' }
    });
    if (result.error) throw result.error;
    if (result.status !== 0) throw new Error(binary + ' exited with status ' + result.status);
}

function copy(from, to) {
    fs.mkdirSync(path.dirname(to), { recursive: true });
    fs.copyFileSync(from, to);
}

function build() {
    run('dotnet', ['publish', path.join('engine', 'CradleToolkit.Cli.csproj'),
        '-c', 'Release', '-o', path.join(runtime, 'engine'), '--nologo',
        '--disable-build-servers', '-p:UseAppHost=false', '-p:NuGetAudit=false'], extension);
    const project = path.join(repo, 'ProjectTemplates', 'CradleMod');
    for (const name of ['CradleMod.csproj', 'CradleMod.targets', 'Main.cminfo', 'ModEntry.cs']) {
        copy(path.join(project, name), path.join(runtime, 'templates', 'project', name));
    }
    for (const format of formats.filter(item => item.folder)) {
        const source = path.join(repo, 'ItemTemplates', 'CradleLoader', format.folder);
        const target = path.join(runtime, 'templates', 'items', format.folder);
        for (const name of [format.source, ...(format.companions ?? []).map(pair => pair[0])]) {
            copy(path.join(source, name), path.join(target, name));
        }
    }
}

function packageVsix() {
    fs.mkdirSync(dist, { recursive: true });
    const stage = fs.mkdtempSync(path.join(dist, 'stage-'));
    const name = meta.name + '-' + meta.version + '-win32-x64';
    const zip = path.join(dist, name + '.zip');
    const output = path.join(dist, name + '.vsix');
    try {
        const target = path.join(stage, 'extension');
        fs.mkdirSync(target);
        for (const item of ['src', 'media', 'package.json', 'package.nls.json', 'package.nls.zh-cn.json', 'README.md', 'runtime']) {
            fs.cpSync(path.join(extension, item), path.join(target, item), { recursive: true,
                filter: name => !name.endsWith('.pdb') });
        }
        copy(path.join(repo, 'LICENSE.txt'), path.join(target, 'LICENSE.txt'));
        fs.writeFileSync(path.join(stage, 'extension.vsixmanifest'), [
            '<?xml version="1.0" encoding="utf-8"?>',
            '<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">',
            '<Metadata><Identity Language="en-US" Id="' + meta.name + '" Version="' + meta.version +
                '" Publisher="' + meta.publisher + '" TargetPlatform="win32-x64"/>',
            '<DisplayName>' + meta.displayName + '</DisplayName><Description xml:space="preserve">Author and build CradleLoader mods.</Description>',
            '<License>extension/LICENSE.txt</License><Categories>Programming Languages,Other</Categories>',
            '<Properties><Property Id="Microsoft.VisualStudio.Code.Engine" Value="' + meta.engines.vscode + '"/>',
            '<Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="workspace"/></Properties></Metadata>',
            '<Installation><InstallationTarget Id="Microsoft.VisualStudio.Code"/></Installation>',
            '<Dependencies/><Assets>',
            '<Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/>',
            '<Asset Type="Microsoft.VisualStudio.Services.Content.Details" Path="extension/README.md" Addressable="true"/>',
            '<Asset Type="Microsoft.VisualStudio.Services.Content.License" Path="extension/LICENSE.txt" Addressable="true"/>',
            '</Assets></PackageManifest>'
        ].join('\n'));
        const types = new Map([['vsixmanifest', 'text/xml'], ['json', 'application/json'], ['js', 'application/javascript'],
            ['css', 'text/css'], ['md', 'text/markdown'], ['txt', 'text/plain']]);
        const entries = fs.readdirSync(target, { recursive: true, withFileTypes: true });
        for (const entry of entries.filter(item => item.isFile())) {
            const suffix = path.extname(entry.name).slice(1).toLowerCase();
            if (suffix && !types.has(suffix)) types.set(suffix, 'application/octet-stream');
        }
        fs.writeFileSync(path.join(stage, '[Content_Types].xml'), [
            '<?xml version="1.0" encoding="utf-8"?>',
            '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">',
            ...Array.from(types, ([extension, type]) => '<Default Extension="' + extension + '" ContentType="' + type + '"/>'),
            '</Types>'
        ].join('\n'));
        run('tar.exe', ['-a', '-c', '-f', zip, '[Content_Types].xml', 'extension.vsixmanifest', 'extension'], stage);
        fs.renameSync(zip, output);
        console.log(output);
    } finally {
        fs.rmSync(stage, { recursive: true, force: true });
    }
}

build();
if (process.argv.includes('--vsix')) packageVsix();
