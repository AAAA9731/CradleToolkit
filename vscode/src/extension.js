const fs = require('node:fs/promises');
const path = require('node:path');
const vscode = require('vscode');
const { CradleEditor } = require('./editor');
const {
    formats, formatFor, findProject, pickProject, projectFiles, projectNamespace,
    label, exists, samePath, sourceHash, xml, replaceTokens, createFiles, atomicWrite, dotnet, itemNamespace
} = require('./project');

const editorType = 'cradleToolkit.editor';
const validName = /^[A-Za-z0-9_][A-Za-z0-9_. -]*$/;
const defaultManifest = 'Main.cminfo';

function activate(context) {
    const diagnostics = vscode.languages.createDiagnosticCollection('CradleToolkit');
    const log = vscode.window.createOutputChannel('CradleToolkit');
    const runtime = context.asAbsolutePath('runtime');
    const projects = new Map();
    const outlines = new Map();
    const builds = new Set();
    let lastEditor;
    const provider = new CradleEditor(context, {
        activate: uri => { lastEditor = uri; },
        outline: uri => outlines.get(uri.toString()) ?? [],
        run: (name, uri, options) => vscode.commands.executeCommand('cradleToolkit.' + name, uri, options),
        source: openSource
    });
    context.subscriptions.push(diagnostics, log, vscode.window.registerCustomEditorProvider(editorType, provider));

    function register(name, action, trust = true) {
        context.subscriptions.push(vscode.commands.registerCommand('cradleToolkit.' + name, async (uri, ...args) => {
            try {
                if (trust) requireTrusted();
                return await action(uri ?? vscode.window.activeTextEditor?.document.uri ?? lastEditor, ...args);
            } catch (error) {
                log.appendLine(error.message);
                await vscode.window.showErrorMessage('CradleToolkit · ' + error.message);
            }
        }));
    }

    function requireTrusted() {
        if (!vscode.workspace.isTrusted) throw new Error(label('Trust the workspace to run CradleToolkit project commands.', '信任此工作区后即可运行 CradleToolkit 项目命令。'));
    }

    async function engine(request, project) {
        const dll = path.join(runtime, 'engine', 'CradleToolkit.Cli.dll');
        if (!await exists(dll)) throw new Error(label('Build the extension first with npm run build, or install its VSIX.', '请先运行 npm run build 构建扩展，或安装打包好的 VSIX。'));
        const response = await dotnet([dll], { project, cwd: project ? path.dirname(project) : runtime,
            input: JSON.stringify({ ...request, language: vscode.env.language }) });
        return JSON.parse(response);
    }

    function inProjectQueue(project, action) {
        const key = project.toLowerCase();
        const next = (projects.get(key) ?? Promise.resolve()).catch(() => {}).then(action);
        projects.set(key, next);
        next.finally(() => { if (projects.get(key) === next) projects.delete(key); }).catch(() => {});
        return next;
    }

    async function generate(paths, project) {
        const root = project ? await projectNamespace(project) : '';
        const files = paths.map(file => ({ path: file, namespace: project ? itemNamespace(root, project, file) : '' }));
        const resources = files.filter(file => formatFor(file.path).extension === 'cres');
        const content = files.filter(file => formatFor(file.path).extension !== 'cres');
        let errors = 0;
        for (const batch of [resources, content]) {
            if (batch.length) errors += await processResults(await engine({ action: 'generate', items: batch }, project), project);
        }
        return errors;
    }

    async function processResults(results, project) {
        let errors = 0;
        for (const result of results) {
            const uri = vscode.Uri.file(result.path);
            const snapshot = await fs.readFile(result.path, 'utf8').catch(error => {
                if (error.code !== 'ENOENT') throw error;
            });
            if (snapshot === undefined || sourceHash(snapshot) !== result.sourceHash) {
                errors++;
                continue;
            }
            const lines = snapshot.split(/\r\n?|\n/);
            const issues = result.diagnostics.map(issue => {
                const line = Math.min(lines.length - 1, Math.max(0, issue.line - 1));
                const start = Math.min(lines[line].length, Math.max(0, issue.column - 1));
                const detail = new vscode.Diagnostic(new vscode.Range(line, start, line, Math.max(start, lines[line].length)),
                    issue.message, issue.isError ? vscode.DiagnosticSeverity.Error : vscode.DiagnosticSeverity.Warning);
                detail.source = 'CradleToolkit';
                return detail;
            });
            if (result.output !== null && project) {
                const target = result.path + '.g.cs';
                const open = vscode.workspace.textDocuments.find(doc => doc.uri.scheme === 'file' && samePath(doc.uri.fsPath, target));
                const prior = await fs.readFile(target, 'utf8').catch(error => {
                    if (error.code !== 'ENOENT') throw error;
                });
                if (open?.isDirty || (prior !== undefined && !/^(?:\uFEFF)?\/\/ (?:CradleSourceHash: [a-f0-9]{64}|<auto-generated)/.test(prior))) {
                    issues.push(new vscode.Diagnostic(new vscode.Range(0, 0, 0, 0),
                        label('Cannot overwrite this C# file: save or move it first.', '无法覆盖此 C# 文件，请先保存或移走它。') + ' ' + path.basename(target),
                        vscode.DiagnosticSeverity.Error));
                } else if (result.output !== prior) {
                    await atomicWrite(target, result.output);
                }
            }
            diagnostics.set(uri, issues);
            errors += issues.filter(issue => issue.severity === vscode.DiagnosticSeverity.Error).length;
            if (path.extname(result.path).toLowerCase() === '.ceffect') {
                outlines.set(uri.toString(), result.sections);
                provider.sendOutline(uri, result.sections);
            }
        }
        return errors;
    }

    async function generateSaved(uri) {
        if (!vscode.workspace.isTrusted || uri.scheme !== 'file' || !formatFor(uri.fsPath)) return;
        try {
            const project = await findProject(uri);
            if (project) await inProjectQueue(project, () => generate([uri.fsPath], project));
            else await generate([uri.fsPath]);
        } catch (error) { log.appendLine(error.message); }
    }

    context.subscriptions.push(vscode.workspace.onDidSaveTextDocument(document => generateSaved(document.uri)));
    provider.onOpen = uri => {
        if (/\.ceffect$/i.test(uri.fsPath)) void generateSaved(uri);
    };

    const removeGenerated = async (uri, renamed) => {
        if (uri.scheme !== 'file' || !formatFor(uri.fsPath)) return;
        diagnostics.delete(uri);
        outlines.delete(uri.toString());
        if (!vscode.workspace.isTrusted) return;
        const project = await findProject(uri);
        if (!project) return;
        await inProjectQueue(project, async () => {
            const output = uri.fsPath + '.g.cs';
            if (await exists(output) && !vscode.workspace.textDocuments.some(doc => doc.uri.scheme === 'file' && samePath(doc.uri.fsPath, output) && doc.isDirty)) {
                const text = await fs.readFile(output, 'utf8');
                if (/^(?:\uFEFF)?\/\/ CradleSourceHash: [a-f0-9]{64}/.test(text)) await fs.unlink(output);
            }
            if (renamed && formatFor(renamed.fsPath) && await findProject(renamed) === project)
                await generate([renamed.fsPath], project);
        });
    };
    context.subscriptions.push(vscode.workspace.onDidDeleteFiles(event => {
        for (const uri of event.files) void removeGenerated(uri).catch(error => log.appendLine(error.message));
    }), vscode.workspace.onDidRenameFiles(event => {
        for (const { oldUri, newUri } of event.files) {
            if (oldUri.scheme === 'file' && newUri.scheme === 'file' && !samePath(oldUri.fsPath, newUri.fsPath)) {
                void removeGenerated(oldUri, newUri).catch(error => log.appendLine(error.message));
            }
        }
    }));

    async function openCustom(file) {
        await vscode.commands.executeCommand('vscode.openWith', vscode.Uri.file(file), editorType);
    }

    async function openSource(uri, line) {
        if (!uri || typeof uri.scheme !== 'string') return;
        await vscode.commands.executeCommand('vscode.openWith', uri, 'default');
        const editor = vscode.window.activeTextEditor;
        if (editor && Number.isInteger(line) && editor.document.uri.toString() === uri.toString()) {
            const position = new vscode.Position(Math.max(0, Math.min(line - 1, editor.document.lineCount - 1)), 0);
            editor.selection = new vscode.Selection(position, position);
            editor.revealRange(editor.selection, vscode.TextEditorRevealType.InCenterIfOutsideViewport);
        }
    }

    async function pickDirectory(title, defaultPath) {
        const result = await vscode.window.showOpenDialog({
            title, defaultUri: defaultPath ? vscode.Uri.file(defaultPath) : undefined,
            canSelectFiles: false, canSelectFolders: true, canSelectMany: false
        });
        return result?.[0].fsPath;
    }

    function nameError(value, simple = false) {
        if (!validName.test(value) || /[. ]$/.test(value) || /^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)/i.test(value))
            return label('Enter a valid file or folder name.', '请输入有效的文件或文件夹名称。');
        if (simple && !/^[A-Za-z_][A-Za-z0-9_]*$/.test(value))
            return label('Use a C# identifier for this filename.', '此文件名须为 C# 标识符。');
    }

    register('newMod', async () => {
        const name = await vscode.window.showInputBox({
            title: label('New CradleLoader mod', '新建 CradleLoader 模组'), prompt: label('Project name', '项目名称'),
            validateInput: value => nameError(value)
        });
        if (!name) return;
        const parent = await pickDirectory(label('Choose a parent folder', '选择项目的上级目录'), vscode.workspace.workspaceFolders?.[0]?.uri.fsPath);
        if (!parent) return;
        const { identifier } = await engine({ action: 'identifier', path: name });
        const ns = identifier;
        const directory = path.join(parent, name);
        const projectTemplate = path.join(runtime, 'templates', 'project');
        const tokens = { safeprojectname: ns, projectname: xml(name) };
        const files = await Promise.all([['CradleMod.csproj', ns + '.csproj'], ['Main.cminfo', defaultManifest],
            ['ModEntry.cs', 'ModEntry.cs'], ['CradleMod.targets', 'CradleMod.targets']].map(async ([source, target]) => [
            path.join(directory, target), replaceTokens(await fs.readFile(path.join(projectTemplate, source), 'utf8'), tokens)
        ]));
        await fs.mkdir(directory);
        await createFiles(files);
        await fs.mkdir(path.join(directory, 'Res'));
        const open = label('Open Folder', '打开文件夹');
        if (vscode.workspace.getWorkspaceFolder(vscode.Uri.file(directory))) {
            await openCustom(path.join(directory, defaultManifest));
        } else if (await vscode.window.showInformationMessage(label('Mod project created.', '已创建模组项目。'), open) === open) {
            await vscode.commands.executeCommand('vscode.openFolder', vscode.Uri.file(directory), { forceNewWindow: true });
        }
    });

    register('newFile', async uri => {
        const project = await pickProject(uri);
        if (!project) return;
        const picked = await vscode.window.showQuickPick(formats.filter(item => item.folder).map(format => ({
            label: '.' + format.extension, description: label(format.en, format.zh), format
        })), { placeHolder: label('Choose a CradleLoader file type', '选择 CradleLoader 文件类型') });
        if (!picked) return;
        const format = picked.format;
        const base = path.dirname(project);
        let directory = base;
        if (uri?.scheme === 'file' && await findProject(uri) === project) {
            const stat = await fs.stat(uri.fsPath);
            directory = stat.isDirectory() ? uri.fsPath : path.dirname(uri.fsPath);
        }
        if (format.extension === 'cres' && !/^Res(?:[\\/]|$)/i.test(path.relative(base, directory))) {
            directory = path.join(base, 'Res');
            await fs.mkdir(directory, { recursive: true });
        }
        const strict = ['citem', 'cplugin', 'cskill', 'cmagic', 'cui', 'cnpc'].includes(format.extension);
        const name = await vscode.window.showInputBox({
            title: label('New CradleLoader file', '新建 CradleLoader 文件'), prompt: label('Filename without extension', '文件名（不含扩展名）'),
            placeHolder: 'Example.' + format.extension, validateInput: value => nameError(value, strict)
        });
        if (!name) return;
        if (format.extension === 'cmapc' && (await projectFiles(project)).some(file => path.extname(file).toLowerCase() === '.cmapc'))
            throw new Error(label('This project already contains a .cmapc file.', '此项目已有 .cmapc 文件。'));
        const { identifier } = await engine({ action: 'identifier', path: name }, project);
        if (strict && identifier !== name) {
            throw new Error(label('The filename is reserved in C#. Choose a different name.', '此文件名是 C# 保留字，请换一个名称。'));
        }
        const rootNamespace = await projectNamespace(project);
        const templateDir = path.join(runtime, 'templates', 'items', format.folder);
        const file = path.join(directory, name + '.' + format.extension);
        const tokens = { safeitemname: identifier, fileinputname: identifier, rootnamespace: itemNamespace(rootNamespace, project, file) };
        const files = await Promise.all([[format.source, name + '.' + format.extension], ...(format.companions ?? [])]
            .map(async ([source, target]) => {
                let content = replaceTokens(await fs.readFile(path.join(templateDir, source), 'utf8'), tokens);
                if (format.extension === 'cmap' && source === format.source) {
                    const info = await engine({ action: 'manifest', path: path.join(base, defaultManifest) }, project);
                    content = content.replace('key="' + identifier + '"', 'key="' + xml(info.id.replace(/[.-]/g, '_') + '_' + identifier) + '"');
                }
                return [path.join(directory, replaceTokens(target, tokens)), content];
            }));
        await createFiles(files);
        await openCustom(file);
        await generateSaved(vscode.Uri.file(file));
    });

    register('modInfo', async uri => {
        const project = await pickProject(uri);
        if (!project) return;
        const manifest = path.join(path.dirname(project), defaultManifest);
        if (!await exists(manifest)) {
            const create = label('Create Main.cminfo', '创建 Main.cminfo');
            if (await vscode.window.showInformationMessage(label('This project has no Main.cminfo.', '此项目缺少 Main.cminfo。'), create) !== create) return;
            const ns = await projectNamespace(project);
            const template = await fs.readFile(path.join(runtime, 'templates', 'project', defaultManifest), 'utf8');
            await createFiles([[manifest, replaceTokens(template, { safeprojectname: ns, projectname: xml(path.basename(project, '.csproj')) })]]);
        }
        return openCustom(manifest);
    });

    register('gameSettings', async uri => {
        const project = await pickProject(uri);
        if (!project) return;
        const current = await engine({ action: 'settings', path: project }, project);
        const options = [
            { label: label('Choose game folder', '选择游戏目录'), description: current.gameDirectory, action: 'folder' },
            { label: current.deploy ? label('Disable deploy after build', '关闭构建后部署') : label('Enable deploy after build', '启用构建后部署'), action: 'deploy' },
            { label: label('Use aic_path.txt or the computer default', '使用 aic_path.txt 或本机默认目录'), action: 'clear' }
        ];
        const option = await vscode.window.showQuickPick(options, { title: label('Game folder and deployment', '游戏目录和部署') });
        if (!option) return;
        let gameDirectory;
        if (option.action === 'folder') {
            gameDirectory = await pickDirectory(label('Choose the AliceInCradle folder', '选择 AliceInCradle 游戏目录'), current.gameDirectory || undefined);
            if (!gameDirectory) return;
            if (!await exists(path.join(gameDirectory, 'AliceInCradle_Data', 'Managed', 'Assembly-CSharp.dll')) ||
                !await exists(path.join(gameDirectory, 'BepInEx', 'plugins', 'CradleLoader', 'CradleLoader.dll'))) {
                throw new Error(label('Choose the AliceInCradle folder with CradleLoader installed.', '请选择已安装 CradleLoader 的 AliceInCradle 游戏目录。'));
            }
        } else if (option.action === 'clear') {
            gameDirectory = '';
        }
        const settingsFile = vscode.workspace.textDocuments.find(doc => doc.uri.scheme === 'file' && samePath(doc.uri.fsPath, project + '.user'));
        if (settingsFile?.isDirty && !await settingsFile.save()) return;
        await engine({ action: 'settings', path: project, gameDirectory,
            deploy: option.action === 'deploy' ? !current.deploy : current.deploy }, project);
        vscode.window.showInformationMessage(label('Local mod settings saved.', '已保存模组的本机设置。'));
    });

    register('generate', async uri => {
        if (!await vscode.workspace.saveAll(false)) return;
        const project = await pickProject(uri);
        if (!project) return;
        const preselected = uri?.scheme === 'file' && formatFor(uri.fsPath) && await findProject(uri) === project;
        const count = await inProjectQueue(project, async () => generate(preselected ? [uri.fsPath] : await projectFiles(project), project));
        if (count) await vscode.commands.executeCommand('workbench.actions.view.problems');
        else vscode.window.showInformationMessage(label('CradleToolkit generation finished.', 'CradleToolkit 生成完成。'));
    });

    register('source', openSource, false);

    register('companion', async (uri, selected) => {
        if (!uri || uri.scheme !== 'file') return;
        const project = await pickProject(uri);
        if (!project || !await vscode.workspace.saveAll(false)) return;
        const callbacks = { '.citem': ['OnUse', 'OnExplode', 'OnEat'], '.cplugin': ['OnEquip'], '.cskill': ['OnEnable', 'OnTrigger'] };
        const ext = path.extname(uri.fsPath).toLowerCase();
        let callback = typeof selected === 'string' ? selected : selected?.callback;
        if (!callback && callbacks[ext]?.length > 1) {
            callback = await vscode.window.showQuickPick(callbacks[ext], { placeHolder: label('Choose a callback', '选择回调方法') });
            if (!callback) return;
        }
        const result = await inProjectQueue(project, async () => engine({ action: 'companion', path: uri.fsPath,
            namespace: itemNamespace(await projectNamespace(project), project, uri.fsPath), callback, marker: selected?.marker }, project));
        await openSource(vscode.Uri.file(result.path), result.line);
    });

    async function buildMod(uri, exporting) {
        const project = await pickProject(uri);
        if (!project || builds.has(project.toLowerCase())) return;
        builds.add(project.toLowerCase());
        try {
            if (!await vscode.workspace.saveAll(false)) return;
            const folder = path.dirname(project);
            const manifest = path.join(folder, defaultManifest);
            const configuration = exporting ? 'Release' : await vscode.window.showQuickPick(['Debug', 'Release'],
                { placeHolder: label('Build configuration', '构建配置') });
            if (!configuration) return;
            let destination;
            let mod;
            if (exporting) {
                mod = await engine({ action: 'manifest', path: manifest }, project);
                destination = await vscode.window.showSaveDialog({
                    title: label('Export .cmod', '导出 .cmod'), filters: { 'CradleLoader mod': ['cmod'] },
                    defaultUri: vscode.Uri.file(path.join(folder, mod.id + '-' + mod.version + '.cmod'))
                });
                if (!destination) return;
                if (!/\.cmod$/i.test(destination.fsPath)) destination = vscode.Uri.file(destination.fsPath + '.cmod');
            }
            await vscode.window.withProgress({
                location: vscode.ProgressLocation.Notification, title: label('Building CradleLoader mod', '正在构建 CradleLoader 模组')
            }, async () => {
                const errors = await inProjectQueue(project, async () => generate(await projectFiles(project), project));
                if (errors) {
                    await vscode.commands.executeCommand('workbench.actions.view.problems');
                    throw new Error(label('Fix the generation errors listed in Problems, then build again.', '请修复“问题”面板中的生成错误，再重新构建。'));
                }
                log.show(true);
                log.appendLine('dotnet build ' + path.basename(project) + ' -c ' + configuration);
                let output = '';
                await dotnet(['build', project, '-c', configuration, '--nologo',
                    ...(exporting ? ['-p:CradleModDeploy=false'] : [])],
                { cwd: folder, project, onOutput: chunk => { output += chunk; log.append(chunk); } });
                if (destination) {
                    const packages = [...output.matchAll(/^\s*.+? -> (.+[\\/]cmod[\\/][^\r\n]+\.cmod)\s*$/gmi)]
                        .map(match => match[1].trim());
                    const file = packages.find(candidate => path.basename(candidate).toLowerCase() === (mod.id + '.cmod').toLowerCase());
                    if (!file || !await exists(file)) throw new Error(label('The build succeeded, but its .cmod file was not reported.', '已构建，但未找到构建输出中的 .cmod 路径。'));
                    if (!samePath(file, destination.fsPath)) await fs.copyFile(file, destination.fsPath);
                    vscode.window.showInformationMessage(label('Exported ', '已导出 ') + path.basename(destination.fsPath));
                } else {
                    vscode.window.showInformationMessage(label('CradleLoader mod built.', 'CradleLoader 模组构建完成。'));
                }
            });
        } finally { builds.delete(project.toLowerCase()); }
    }

    register('build', uri => buildMod(uri, false));
    register('export', uri => buildMod(uri, true));
}

module.exports = { activate };
