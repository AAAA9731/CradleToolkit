/* global acquireVsCodeApi, cradlePreview */
'use strict';

const vscode = acquireVsCodeApi();
const app = document.querySelector('#app');
const parser = new DOMParser();
const serializer = new XMLSerializer();
const stored = vscode.getState() ?? {};
let session;
let draft;
let selection = [];
let pending = false;
let notice = '';
let conflict = false;
let submitted;
let saveNext = false;
let editTimer;

const tr = (en, zh) => session?.locale === 'zh' ? zh : en;
const make = (tag, text, className) => {
    const element = document.createElement(tag);
    if (text !== undefined) element.textContent = text;
    if (className) element.className = className;
    return element;
};

function button(text, action, className = 'secondary') {
    const element = make('button', text, className);
    element.type = 'button';
    element.addEventListener('click', action);
    return element;
}

function remember() {
    vscode.setState(draft !== session.text ? { draft, version: session.version, source: session.text, conflict } : {});
}

function changed(text) {
    draft = text;
    remember();
    updateStatus();
    clearTimeout(editTimer);
    editTimer = setTimeout(() => send(false), 250);
}

function send(save) {
    if (session.readonly || conflict) return;
    if (pending) {
        saveNext ||= save;
        return;
    }
    if (draft === session.text && !save) return;
    pending = true;
    submitted = draft;
    vscode.postMessage({ type: 'apply', text: draft, version: session.version, requestId: 1, save });
    updateStatus();
}

function runCommand(command, options = {}) {
    if (draft !== session.text || conflict) {
        notice = tr('Save the current changes first.', '请先保存当前修改。');
        updateStatus();
        return;
    }
    vscode.postMessage({ type: 'command', command, ...options });
}

function updateStatus() {
    const different = draft !== session?.text;
    const main = app.querySelector('#save');
    if (!main) return;
    main.disabled = pending || session.readonly || conflict;
    const status = app.querySelector('#status');
    status.textContent = notice || (different ? tr('Updating document…', '正在更新文档…') : '');
    app.querySelector('#reload').hidden = !conflict;
}

window.addEventListener('message', ({ data }) => {
    if (data.type === 'outline' && session) {
        session.sections = data.sections;
        if (session.extension === 'ceffect' && document.activeElement?.tagName !== 'TEXTAREA') render();
        else if (session.extension === 'ceffect') fillOutline(app.querySelector('.outline-items'));
        return;
    }
    if (data.type !== 'document') return;
    const previous = session;
    const current = draft;
    const localSubmit = submitted;
    session = data;
    pending = false;
    submitted = undefined;
    notice = '';
    if (!previous) {
        draft = typeof stored.draft === 'string' && stored.source === data.text ? stored.draft : data.text;
        conflict = Boolean(stored.conflict && draft !== data.text);
    } else if ((data.rejected || (!data.requestId && current !== previous.text)) && current !== data.text) {
        conflict = true;
        draft = current;
        notice = tr('The file changed elsewhere. Open source to check it, or reload the editor.', '文件已在别处修改。请打开源文件检查，或重新加载编辑器。');
    } else if (data.requestId && !data.rejected) {
        draft = current === localSubmit ? data.text : current;
        conflict = false;
    } else {
        draft = data.text;
        conflict = false;
    }
    remember();
    const source = app.querySelector('textarea.source');
    if (previous && data.requestId && !data.rejected && (!source || session.extension === 'ceffect' || !data.saved)) updateStatus();
    else if (source && !data.requestId && draft === current) updateStatus();
    else render();
    if (saveNext || (data.requestId && draft !== data.text)) {
        const save = saveNext;
        saveNext = false;
        send(save);
    }
});

document.addEventListener('keydown', event => {
    if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === 's' && session) {
        event.preventDefault();
        send(true);
    }
});

function render() {
    app.replaceChildren();
    const header = make('header');
    const identity = make('div', undefined, 'identity');
    identity.append(make('div', session.kind, 'kind'), make('h1', session.name));
    const actions = make('div', undefined, 'actions');
    const save = button(tr('Save', '保存'), () => send(true), 'primary');
    save.id = 'save';
    const reload = button(tr('Reload', '重新加载'), () => {
        draft = session.text;
        conflict = false;
        notice = '';
        remember();
        render();
    });
    reload.id = 'reload';
    actions.append(reload, button(tr('Source', '源文件'), () => vscode.postMessage({ type: 'source' })), save);
    header.append(identity, actions);
    app.append(header);
    const tools = make('div', undefined, 'tools');
    const command = (name, en, zh) => button(tr(en, zh), () => runCommand(name), 'quiet');
    if (session.extension === 'cminfo') {
        tools.append(command('gameSettings', 'Game folder and deployment', '游戏目录和部署'),
            command('export', 'Export .cmod', '导出 .cmod'));
    }
    if (['cui', 'cmap', 'cmagic', 'citem', 'cplugin', 'cskill'].includes(session.extension)) {
        tools.append(command('companion', 'C# companion', 'C# 伴随文件'));
    }
    const status = make('div');
    status.id = 'status';
    status.setAttribute('role', 'status');
    tools.append(status);
    app.append(tools);

    if (session.extension === 'ceffect') renderSource();
    else if (session.extension === 'cai') renderJson();
    else renderXml();
    updateStatus();
}

function renderSource(message) {
    const body = make('main', undefined, 'split source-split');
    const editor = make('section', undefined, 'source-panel');
    if (message) editor.append(make('p', message, 'message'));
    const source = make('textarea', undefined, 'source');
    source.setAttribute('aria-label', tr('Source text', '源文件文本'));
    source.spellcheck = false;
    source.readOnly = session.readonly;
    source.value = draft;
    source.addEventListener('input', () => changed(source.value));
    editor.append(source);
    body.append(editor);
    if (session.extension === 'ceffect') {
        const outline = make('aside');
        outline.append(make('h2', tr('Sections', '段落')));
        const list = make('div', undefined, 'outline-items');
        fillOutline(list);
        outline.append(list);
        body.append(outline);
    }
    app.append(body);
}

function fillOutline(list) {
    if (!list) return;
    list.replaceChildren();
    for (const section of session.sections) {
        const entry = button(section.key, () => vscode.postMessage({ type: 'source', line: section.line }), 'outline-entry');
        entry.append(make('small', section.kind + ' · ' + section.line));
        list.append(entry);
    }
    if (!session.sections.length) list.append(make('p', tr('Sections appear after validation.', '验证后显示段落。'), 'message'));
}

const attributes = {
    Mod: 'Id Version', 'Mod/Dependencies/Mod': 'Id MinVersion',
    CItem: 'Id NameKey DescriptionKey Icon Color Price StackLimit Category Kind OnUse',
    CPlugin: 'Id ItemId TitleKey DescriptionKey Icon Cost OnEquip',
    CSkill: 'Id ItemId TitleKey DescriptionKey Icon Unlock Tab TriggerKey OnEnable',
    CNpc: 'Id CharacterResource InitialPose Width Height MaxHp MaxMp HitType Faction DefaultBehavior',
    Magic: 'Id Name Description Icon', Base: 'MpCost CastTime MpCrystalizeRatio NeutralCrystalizeRatio PrepareTime ManaDrainLock ProjectilePower ShotgunRatio SuperArmorTiredTime',
    Recipe: 'Id Kind Unlock Title Description Result', Ingredient: 'Item Category Recipe Need Influence',
    Language: 'Code Name Enabled', Entry: 'Key Comment', Value: 'Lang',
    cmap: 'key width height background comment', layer: 'name key color comment', link: 'map lp toMap toLp oneWay',
    Window: 'Width Height ViewModel AutoRegister Internal UseCanvas', Text: 'Text Width Height X Y Name',
    Button: 'Title Name Skin Width Height X Y OnClick', Image: 'Resource Width Height X Y',
    Canvas: 'Width Height X Y', Panel: 'Width Height X Y', Input: 'Name Width Height Text',
    chip: 'image x y visualWidth visualHeight rotation flip opacity', picture: 'image x y visualWidth visualHeight rotation flip opacity',
    labelPoint: 'key x y width height command comment', gradation: 'key x y width height startColor endColor',
    subMap: 'target x y baseX baseY scaleX scaleY', joint: 'x y thickness', point: 'x y chip'
};

const children = {
    Mod: 'Name Author Description Url GameVersion Dependencies', Dependencies: 'Mod',
    CRes: 'Image Texture Audio Pxls Video Bytes',
    'CradleLoader.Lang': 'Languages Entry', Languages: 'Language', Entry: 'Neutral Value',
    CraftTable: 'Recipe', Recipe: 'Ingredient Choice',
    Magic: 'Base Properties', Properties: 'Property',
    CItem: 'Use Cooking Staff Grenade Chest Food',
    cmap: 'layers script', layers: 'layer', layer: 'chip picture labelPoint gradation subMap joint', joint: 'point',
    cmapc: 'link editor', editor: 'node',
    Window: 'Text Button Separator Br ButtonMulti Checks Radio Slider Input NumCounter ColorCell Image Custom SearchBar Canvas Panel List',
    Canvas: 'Text Button Image Input Panel', Panel: 'Text Button Image Input Canvas', List: 'Text Button Image'
};

const defaults = {
    Name: {}, Author: {}, Description: {}, Url: {}, GameVersion: {},
    'Dependencies/Mod': { Id: 'other.mod' },
    'CraftTable/Recipe': { Id: 'RecipeId', Kind: 'Cook', Unlock: 'Start', Title: 'New recipe' },
    Ingredient: { Category: 'VEGI', Need: '1', Influence: '100' },
    Language: { Code: 'en', Name: 'English', Enabled: 'true' },
    Entry: { Key: 'new_key' }, Value: { Lang: 'en' },
    link: { map: '', lp: '', toMap: '', toLp: '' },
    layer: { name: 'layer', key: 'false', color: '#7F7F7F' },
    labelPoint: { key: 'point', x: '0', y: '0', width: '1', height: '1', visualWidth: '1', visualHeight: '1' },
    chip: { image: '', x: '0', y: '0', visualWidth: '1', visualHeight: '1' },
    picture: { image: '', x: '0', y: '0', visualWidth: '1', visualHeight: '1' },
    gradation: { key: 'gradient', x: '0', y: '0', width: '1', height: '1', visualWidth: '1', visualHeight: '1', startColor: '#FFFFFF', endColor: '#000000' },
    subMap: { target: '', x: '0', y: '0', visualWidth: '1', visualHeight: '1' },
    joint: { x: '0', y: '0', visualWidth: '1', visualHeight: '1' }, point: { x: '0', y: '0' },
    Text: { Text: 'Text' }, Button: { Title: 'Button' },
    Canvas: { Width: '200', Height: '120' }, Panel: { Width: '200', Height: '120' }
};

const resourceKinds = new Set(children.CRes.split(' '));
const booleanFields = new Set(['AutoRegister', 'Internal', 'UseCanvas', 'OnUse', 'OnEquip', 'OnEnable', 'Enabled', 'OneWay', 'oneWay', 'flip']);
const layout = body => {
    const main = make('main', undefined, 'split');
    const outline = make('aside');
    outline.append(make('h2', tr('Structure', '结构')));
    main.append(outline, body);
    app.append(main);
    return outline;
};

function treeButton(text, depth, current, select) {
    const item = button(text, select, 'tree-entry');
    item.style.setProperty('--depth', Math.min(depth, 12));
    if (current) item.setAttribute('aria-current', 'true');
    item.title = text;
    return item;
}

function field(title, value, change, options = {}) {
    const group = make('label', undefined, 'field');
    group.append(make('span', title));
    const control = make(options.multiline ? 'textarea' : 'input');
    control.spellcheck = false;
    control.disabled = session.readonly;
    if (options.boolean) {
        control.type = 'checkbox';
        control.checked = String(value).toLowerCase() === 'true';
        control.addEventListener('change', () => change(control.checked));
    } else {
        control.value = value ?? '';
        control.addEventListener('input', () => change(control.value));
    }
    group.append(control);
    return group;
}

function xmlTitle(node) {
    const id = ['Id', 'id', 'Key', 'key', 'Name', 'name', 'Code', 'Lang', 'Title', 'image', 'map']
        .map(name => node.getAttribute(name)).find(value => value);
    return node.localName + (id ? '  ' + id : '');
}

function renderXml() {
    const model = parser.parseFromString(draft || '<empty/>', 'application/xml');
    if (!draft.trim() || model.getElementsByTagName('parsererror').length) {
        renderSource(tr('Repair the XML to use the structured editor.', '修正 XML 后即可使用结构化编辑器。'));
        return;
    }
    const root = model.documentElement;
    const body = make('section', undefined, 'inspector');
    const outline = layout(body);
    let selected = root;
    for (const i of selection) selected = selected.children[i] ?? selected;

    const select = indices => { selection = indices; render(); };
    const xmlPath = node => node === root ? [] : [...xmlPath(node.parentElement), Array.from(node.parentElement.children).indexOf(node)];
    const update = () => {
        const declaration = draft.match(/^\s*<\?xml[^?]*\?>[ \t]*(?:\r?\n)?/)?.[0] ?? '';
        const content = serializer.serializeToString(model).replace(/^<\?xml[^?]*\?>\r?\n?/, '');
        changed((declaration + content).replace(/\r\n?/g, '\n').replace(/\n?$/, draft.endsWith('\n') ? '\n' : ''));
        const preview = body.querySelector('.preview');
        if (preview) preview.replaceChildren(cradlePreview.xml(root, session.extension, node => select(xmlPath(node)), tr));
    };

    function walk(node, indices) {
        outline.append(treeButton(xmlTitle(node), indices.length, node === selected, () => select(indices)));
        Array.from(node.children).forEach((child, index) => walk(child, [...indices, index]));
    }
    walk(root, []);
    if (['cui', 'cmap', 'cmapc'].includes(session.extension)) {
        const preview = make('div', undefined, 'preview');
        preview.append(cradlePreview.xml(root, session.extension, node => select(xmlPath(node)), tr));
        body.append(preview);
    }
    const heading = make('div', undefined, 'section-heading');
    heading.append(make('h2', xmlTitle(selected)));
    if (session.extension === 'cmap' && !session.readonly) {
        const eventButtons = make('div', undefined, 'actions');
        if (selected === root) {
            eventButtons.append(button(tr('On enter', '进入事件'), () => runCommand('companion', { callback: 'Enter' }), 'quiet'));
        } else if (selected.localName === 'labelPoint' && selected.getAttribute('key')) {
            for (const [callback, en, zh] of [['Check', 'On check', '检查事件'], ['Stand', 'On step', '踩入事件']]) {
                eventButtons.append(button(tr(en, zh), () => runCommand('companion',
                    { callback, marker: selected.getAttribute('key') }), 'quiet'));
            }
        }
        if (eventButtons.childElementCount) heading.append(eventButtons);
    }
    if (selected !== root && !session.readonly) {
        heading.append(button(tr('Remove', '移除'), () => {
            if (selected.previousSibling?.nodeType === 3 && !selected.previousSibling.nodeValue.trim()) selected.previousSibling.remove();
            selected.remove();
            update();
            select(selection.slice(0, -1));
        }, 'quiet'));
    }
    body.append(heading);
    const fields = make('div', undefined, 'fields');
    const parentName = selected.parentElement?.localName ?? '';
    const attributeList = selected.localName === 'Mod' && parentName === 'Dependencies' ? attributes['Mod/Dependencies/Mod']
        : parentName === 'CRes' ? 'Name File' : attributes[selected.localName] ?? '';
    const names = new Set([...Array.from(selected.attributes, attr => attr.name), ...attributeList.split(' ').filter(Boolean)]);
    for (const key of names) {
        fields.append(field(key, selected.getAttribute(key), value => {
            selected.setAttribute(key, String(value));
            update();
        }, { boolean: booleanFields.has(key) }));
    }
    if (selected === root && session.extension === 'cminfo' && root.localName === 'Mod') {
        const manifestFields = [
            ['Name', 'Name', '名称'], ['Author', 'Author', '作者'], ['Description', 'Description', '简介'],
            ['Url', 'URL', '链接'], ['GameVersion', 'Game version', '游戏版本']
        ];
        for (const [key, en, zh] of manifestFields) {
            let element = Array.from(root.children).find(child => child.localName === key);
            fields.append(field(tr(en, zh), element?.textContent, value => {
                if (!element) {
                    element = model.createElement(key);
                    root.append(model.createTextNode('\n  '), element, model.createTextNode('\n'));
                }
                const text = Array.from(element.childNodes).find(node => node.nodeType === 3 || node.nodeType === 4);
                if (text?.nodeType === 4 && !value.includes(']]>')) text.nodeValue = value;
                else if (text?.nodeType === 3) text.nodeValue = value;
                else if (text) text.replaceWith(model.createTextNode(value));
                else element.append(model.createTextNode(value));
                update();
            }, { multiline: key === 'Description' }));
        }
    }
    if (!selected.children.length && (!names.size || ['Neutral', 'Value', 'script', 'Description'].includes(selected.localName))) {
        fields.append(field(tr('Text', '文本'), selected.textContent, value => {
            const textNodes = Array.from(selected.childNodes).filter(child => child.nodeType === 3 || child.nodeType === 4);
            if (textNodes.length === 1 && textNodes[0].nodeType === 4 && !value.includes(']]>')) textNodes[0].nodeValue = value;
            else {
                textNodes.forEach(node => node.remove());
                selected.append(model.createTextNode(value));
            }
            update();
        }, { multiline: true }));
    }
    body.append(fields);

    if (!session.readonly) {
        const controls = make('div', undefined, 'edit-controls');
        const attrInput = make('input');
        attrInput.placeholder = tr('Attribute name', '属性名');
        attrInput.setAttribute('aria-label', attrInput.placeholder);
        controls.append(attrInput, button(tr('Add attribute', '添加属性'), () => {
            const key = attrInput.value.trim();
            if (/^[A-Za-z_][\w.-]*$/.test(key) && !selected.hasAttribute(key)) {
                selected.setAttribute(key, '');
                update();
                render();
            }
        }));
        const custom = make('input');
        custom.placeholder = tr('Element name', '元素名');
        custom.setAttribute('aria-label', custom.placeholder);
        const list = make('datalist');
        list.id = 'elements';
        custom.setAttribute('list', list.id);
        for (const name of (children[selected.localName] ?? '').split(' ').filter(Boolean)) {
            const option = make('option');
            option.value = name;
            list.append(option);
        }
        controls.append(custom, list, button(tr('Add element', '添加元素'), () => {
            const type = custom.value.trim();
            if (!/^[A-Za-z_][\w.-]*$/.test(type)) return;
            const namespace = selected.namespaceURI;
            const node = namespace ? model.createElementNS(namespace, selected.prefix ? selected.prefix + ':' + type : type)
                : model.createElement(type);
            const values = defaults[selected.localName + '/' + type] ?? defaults[type] ??
                (selected.localName === 'CRes' && resourceKinds.has(type) ? { Name: '', File: '' } : {});
            for (const [key, value] of Object.entries(values)) node.setAttribute(key, value);
            const closing = selected.lastChild;
            const indent = '\n' + '  '.repeat(selection.length + 1);
            if (closing?.nodeType === 3 && !closing.nodeValue.trim()) {
                selected.insertBefore(model.createTextNode(indent), closing);
                selected.insertBefore(node, closing);
            } else {
                selected.append(model.createTextNode(indent), node, model.createTextNode('\n' + '  '.repeat(selection.length)));
            }
            update();
            select([...xmlPath(selected), selected.children.length - 1]);
        }));
        body.append(controls);
    }
}

function renderJson() {
    let model;
    try { model = JSON.parse(draft); } catch {
        renderSource(tr('Repair the JSON to use the behavior editor.', '修正 JSON 后即可使用行为编辑器。'));
        return;
    }
    if (!model || typeof model !== 'object' || Array.isArray(model)) {
        renderSource(tr('A behavior document must be a JSON object.', '行为文件必须是 JSON 对象。'));
        return;
    }
    const body = make('section', undefined, 'inspector');
    const outline = layout(body);
    const get = (trail) => trail.reduce((value, key) => value?.[key], model);
    const isObject = value => value !== null && typeof value === 'object';
    let selected = get(selection);
    if (!isObject(selected)) { selection = []; selected = model; }
    const select = trail => { selection = trail; render(); };
    const preview = make('div', undefined, 'preview');
    const draw = () => preview.replaceChildren(cradlePreview.behavior(model, select, tr));
    const update = () => {
        changed(JSON.stringify(model, null, 2) + '\n');
        draw();
    };
    function walk(value, trail, name) {
        const caption = value.id ?? value.name ?? name;
        outline.append(treeButton(String(caption), trail.length, get(selection) === value, () => select(trail)));
        for (const [key, child] of Object.entries(value)) {
            if (isObject(child)) walk(child, [...trail, key], key);
        }
    }
    walk(model, [], tr('Behavior', '行为'));
    draw();
    body.append(preview);
    const heading = make('div', undefined, 'section-heading');
    heading.append(make('h2', String(selected.id ?? selected.name ?? selection.at(-1) ?? tr('Behavior', '行为'))));
    if (selection.length && !session.readonly) heading.append(button(tr('Remove', '移除'), () => {
        const parent = get(selection.slice(0, -1));
        if (Array.isArray(parent)) parent.splice(Number(selection.at(-1)), 1);
        else delete parent[selection.at(-1)];
        update();
        select(selection.slice(0, -1));
    }, 'quiet'));
    body.append(heading);
    const fields = make('div', undefined, 'fields');
    for (const [key, value] of Object.entries(selected)) {
        if (isObject(value)) continue;
        fields.append(field(key, value, text => {
            selected[key] = typeof value === 'number' && Number.isFinite(Number(text)) ? Number(text) : text;
            update();
        }, { boolean: typeof value === 'boolean' }));
    }
    body.append(fields);
    if (session.readonly) return;
    const controls = make('div', undefined, 'edit-controls');
    const jsonInput = make('input');
    jsonInput.placeholder = tr('JSON value, e.g. "id"', 'JSON 值，例如 "id"');
    jsonInput.setAttribute('aria-label', jsonInput.placeholder);
    const keyInput = make('input');
    keyInput.placeholder = tr('Property name', '属性名');
    keyInput.setAttribute('aria-label', keyInput.placeholder);
    if (!Array.isArray(selected)) controls.append(keyInput);
    controls.append(jsonInput, button(tr('Add value', '添加值'), () => {
        try {
            const value = JSON.parse(jsonInput.value);
            if (Array.isArray(selected)) selected.push(value);
            else if (keyInput.value && !Object.hasOwn(selected, keyInput.value)) {
                Object.defineProperty(selected, keyInput.value, { value, writable: true, enumerable: true, configurable: true });
            } else return;
            update();
            render();
        } catch { jsonInput.setCustomValidity(tr('Enter a valid JSON value.', '请输入有效 JSON 值。')); jsonInput.reportValidity(); }
    }));
    jsonInput.addEventListener('input', () => jsonInput.setCustomValidity(''));
    if (Array.isArray(selected) && selection.at(-1) === 'nodes') controls.append(button(tr('Add behavior node', '添加行为节点'), () => {
        let number = selected.length + 1;
        while (selected.some(node => node?.id === 'node' + number)) number++;
        selected.push({ id: 'node' + number, name: 'Sequence', type: 'Sequence', ports: {}, children: [] });
        update();
        select([...selection, String(selected.length - 1)]);
    }));
    body.append(controls);
}

vscode.postMessage({ type: 'ready' });
