/* exported cradlePreview */
'use strict';

const cradlePreview = (() => {
    const clamp = (value, fallback, min, max) => {
        const number = Number(value);
        return value === null || !Number.isFinite(number) ? fallback : Math.max(min, Math.min(max, number));
    };
    const attrNumber = (element, name, fallback, min, max) => clamp(element.getAttribute(name), fallback, min, max);
    const html = (tag, className, text) => {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text) node.textContent = text;
        return node;
    };

    function control(label, css, onClick) {
        const button = html('button', css, label);
        button.type = 'button';
        button.addEventListener('click', onClick);
        return button;
    }

    function graph(entries, edges, tr) {
        const viewport = html('div', 'preview-scroll');
        const plot = html('div', 'graph');
        const width = Math.max(320, ...entries.map(entry => entry.x + 158));
        const height = Math.max(100, ...entries.map(entry => entry.y + 58));
        plot.style.width = width + 'px';
        plot.style.height = height + 'px';
        const canvas = html('canvas', 'graph-lines');
        canvas.width = width;
        canvas.height = height;
        const ctx = canvas.getContext('2d');
        ctx.lineWidth = 1.8;
        ctx.strokeStyle = getComputedStyle(document.body).getPropertyValue('--vscode-focusBorder').trim() || '#77b1f7';
        for (const [one, two] of edges) {
            if (!one || !two) continue;
            const x1 = one.x + 66, y1 = one.y + 18, x2 = two.x + 66, y2 = two.y + 18;
            const middle = (y1 + y2) / 2;
            ctx.beginPath();
            ctx.moveTo(x1, y1);
            ctx.bezierCurveTo(x1, middle, x2, middle, x2, y2);
            ctx.stroke();
        }
        plot.append(canvas);
        for (const entry of entries) {
            const item = control(entry.label, 'graph-node', entry.select);
            item.style.left = entry.x + 'px';
            item.style.top = entry.y + 'px';
            item.title = entry.label;
            plot.append(item);
        }
        if (!entries.length) plot.append(html('p', 'empty', tr('Add a node or link to see its layout.', '添加节点或连接后显示布局。')));
        viewport.append(plot);
        return viewport;
    }

    function behavior(model, select, tr) {
        const trees = Array.isArray(model.trees) ? model.trees : [];
        const treeIndex = Math.max(0, trees.findIndex(tree => tree?.id === model.mainTree));
        const tree = trees[treeIndex];
        const nodes = Array.isArray(tree?.nodes) ? tree.nodes.slice(0, 160) : [];
        const entries = nodes.filter(node => node && typeof node === 'object').map(node => ({
            id: node.id, label: String(node.name || node.type || node.id || '?'),
            select: () => select(['trees', String(treeIndex), 'nodes', String(nodes.indexOf(node))]),
            children: Array.isArray(node.children) ? node.children : []
        }));
        const index = new Map(entries.map(entry => [entry.id, entry]));
        const levels = new Map();
        const visit = (entry, depth) => {
            if (!entry || entry.x !== undefined) return;
            const column = levels.get(depth) ?? 0;
            entry.x = 18 + 150 * column;
            entry.y = 18 + 65 * depth;
            levels.set(depth, column + 1);
            entry.children.forEach(child => visit(index.get(child), depth + 1));
        };
        visit(index.get(tree?.root), 0);
        entries.forEach(entry => visit(entry, 0));
        return graph(entries, entries.flatMap(entry => entry.children.map(child => [entry, index.get(child)])), tr);
    }

    function connections(root, select, tr) {
        const links = Array.from(root.children).filter(node => node.localName === 'link').slice(0, 160);
        const entries = new Map();
        for (const node of links) {
            for (const key of ['map', 'toMap']) {
                const value = node.getAttribute(key);
                if (value && !entries.has(value)) {
                    const index = entries.size;
                    entries.set(value, { label: value, x: 18 + index % 4 * 150, y: 18 + Math.floor(index / 4) * 70, select: () => select(node) });
                }
            }
        }
        return graph([...entries.values()], links.map(node => [entries.get(node.getAttribute('map')), entries.get(node.getAttribute('toMap'))]), tr);
    }

    function map(root, select) {
        const viewport = html('div', 'preview-scroll map-preview');
        const plot = html('div', 'map-cells');
        const width = attrNumber(root, 'width', 32, 1, 256);
        const height = attrNumber(root, 'height', 18, 1, 256);
        const size = Math.min(18, 680 / width, 370 / height);
        plot.style.width = width * size + 'px';
        plot.style.height = height * size + 'px';
        plot.style.backgroundSize = size + 'px ' + size + 'px';
        const background = root.getAttribute('background');
        if (/^#[0-9a-f]{6,8}$/i.test(background)) plot.style.backgroundColor = background;
        const palette = { chip: '#59697e', picture: '#a36e32', labelPoint: '#277557', gradation: '#795f9c', subMap: '#347ba2', joint: '#89632c' };
        for (const item of Array.from(root.querySelectorAll('layers > layer > *')).slice(0, 1800)) {
            const key = item.localName;
            if (!Object.hasOwn(palette, key)) continue;
            const text = item.getAttribute('label') || item.getAttribute('key') || item.getAttribute('image') || key;
            const mark = control('', 'map-mark', () => select(item));
            mark.title = text;
            mark.setAttribute('aria-label', text);
            mark.style.backgroundColor = palette[key];
            mark.style.left = attrNumber(item, 'x', 0, -width, 2 * width) * size + 'px';
            mark.style.top = attrNumber(item, 'y', 0, -height, 2 * height) * size + 'px';
            mark.style.width = Math.max(7, attrNumber(item, 'width', attrNumber(item, 'visualWidth', 1, 0, width), 0, width) * size) + 'px';
            mark.style.height = Math.max(7, attrNumber(item, 'height', attrNumber(item, 'visualHeight', 1, 0, height), 0, height) * size) + 'px';
            plot.append(mark);
        }
        viewport.append(plot);
        return viewport;
    }

    function cui(root, select) {
        const viewport = html('div', 'preview-scroll cui-preview');
        const frame = html('div', 'cui-window');
        frame.style.width = attrNumber(root, 'Width', 400, 100, 900) + 'px';
        frame.style.minHeight = attrNumber(root, 'Height', 300, 72, 520) + 'px';
        function draw(parent, target, depth) {
            if (depth > 12) return;
            for (const child of Array.from(parent.children).slice(0, 120)) {
                const kind = child.localName;
                if (kind === 'Br') {
                    target.append(html('div', 'cui-break'));
                    continue;
                }
                const text = child.getAttribute('Text') || child.getAttribute('Title') || child.getAttribute('Name') || kind;
                const item = control(text, 'cui-part cui-' + kind.toLowerCase(), () => select(child));
                if (child.hasAttribute('Width')) item.style.width = attrNumber(child, 'Width', 100, 16, 800) + 'px';
                if (child.hasAttribute('Height')) item.style.minHeight = attrNumber(child, 'Height', 24, 12, 400) + 'px';
                if (child.children.length) {
                    const group = html('div', 'cui-group');
                    group.append(item);
                    draw(child, group, depth + 1);
                    target.append(group);
                } else target.append(item);
            }
        }
        draw(root, frame, 0);
        viewport.append(frame);
        return viewport;
    }

    return { behavior, xml: (root, extension, select, tr) => extension === 'cmapc' ? connections(root, select, tr)
        : extension === 'cmap' ? map(root, select) : cui(root, select) };
})();
