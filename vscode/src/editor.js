const { randomBytes } = require('node:crypto');
const path = require('node:path');
const vscode = require('vscode');
const { formatFor, cn } = require('./project');

class CradleEditor {
    constructor(context, actions) {
        this.context = context;
        this.actions = actions;
        this.views = new Map();
    }

    sendOutline(uri, sections) {
        this.views.get(uri.toString())?.webview.postMessage({ type: 'outline', sections });
    }

    resolveCustomTextEditor(document, panel) {
        const webview = panel.webview;
        const key = document.uri.toString();
        const format = formatFor(document.uri.fsPath);
        const media = vscode.Uri.joinPath(this.context.extensionUri, 'media');
        const nonce = randomBytes(16).toString('base64');
        webview.options = { enableScripts: true, localResourceRoots: [media] };
        const resource = name => webview.asWebviewUri(vscode.Uri.joinPath(media, name));
        webview.html = [
            '<!doctype html><html><head><meta charset="utf-8">',
            '<meta name="viewport" content="width=device-width,initial-scale=1">',
            '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src ' + webview.cspSource +
                ' \'unsafe-inline\'; script-src \'nonce-' + nonce + '\';">',
            '<link rel="stylesheet" href="' + resource('editor.css') + '">',
            '</head><body><div id="app"></div>',
            '<script nonce="' + nonce + '" src="' + resource('preview.js') + '"></script>',
            '<script nonce="' + nonce + '" src="' + resource('editor.js') + '"></script></body></html>'
        ].join('');
        this.views.set(key, panel);
        if (panel.active) this.actions.activate(document.uri);
        const publish = (requestId, rejected, saved) => webview.postMessage({
            type: 'document', name: path.basename(document.uri.fsPath), extension: format.extension,
            locale: cn ? 'zh' : 'en', kind: cn ? format.zh : format.en, text: document.getText(),
            version: document.version, readonly: vscode.workspace.fs.isWritableFileSystem(document.uri.scheme) === false,
            sections: this.actions.outline(document.uri), requestId, rejected, saved
        });
        let editing = false;
        const disposables = [
            panel.onDidChangeViewState(() => { if (panel.active) this.actions.activate(document.uri); }),
            vscode.workspace.onDidChangeTextDocument(event => {
                if (event.document.uri.toString() === key && !editing) void publish();
            }),
            webview.onDidReceiveMessage(async message => {
                if (message.type === 'ready') {
                    await publish();
                    this.onOpen?.(document.uri);
                } else if (message.type === 'source' && (message.line === undefined || Number.isInteger(message.line))) {
                    await this.actions.source(document.uri, message.line);
                } else if (message.type === 'command' && ['gameSettings', 'export', 'companion'].includes(message.command)) {
                    await document.save();
                    const options = ['Enter', 'Check', 'Stand'].includes(message.callback) &&
                        (message.marker === undefined || typeof message.marker === 'string')
                        ? { callback: message.callback, marker: message.marker } : undefined;
                    await this.actions.run(message.command, document.uri, options);
                } else if (message.type === 'apply' && typeof message.text === 'string' && !editing) {
                    if (message.version !== document.version || vscode.workspace.fs.isWritableFileSystem(document.uri.scheme) === false) {
                        await publish(message.requestId, true);
                        return;
                    }
                    editing = true;
                    let applied = false;
                    try {
                        if (message.text === document.getText()) applied = true;
                        else {
                            const edit = new vscode.WorkspaceEdit();
                            edit.replace(document.uri, new vscode.Range(document.positionAt(0), document.positionAt(document.getText().length)), message.text);
                            applied = await vscode.workspace.applyEdit(edit);
                        }
                        if (applied && message.save) applied = await document.save();
                    } finally {
                        editing = false;
                        await publish(message.requestId, !applied, applied && message.save);
                    }
                }
            })
        ];
        panel.onDidDispose(() => {
            this.views.delete(key);
            for (const disposable of disposables) disposable.dispose();
        });
    }
}

module.exports = { CradleEditor };
