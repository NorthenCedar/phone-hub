"use strict";

const native = window.chrome?.webview;
const byId = id => document.getElementById(id);
const page = document.documentElement;
const gallery = byId("gallery");
const scroll = byId("file-scroll");
const rowSpace = byId("file-space");
const rowsElement = byId("rows");
const albumsElement = byId("albums");
const panels = byId("panels");
const splitter = byId("splitter");
const previewStage = byId("preview-stage");
const searchInput = byId("search");
const searchClear = byId("search-clear");
const viewToggle = byId("view-toggle");
const viewListBtn = byId("view-list");
const viewGridBtn = byId("view-grid");
const uploadBtn = byId("upload");
const saveBtn = byId("save");
const saveLabel = byId("save-label");
const dropOverlay = byId("drop-overlay");
const preview = document.createElement("img");
preview.id = "preview-image";
preview.alt = "选中照片";
preview.draggable = false;
const empty = byId("preview-empty");
const rowHeight = 26;
const gridRowHeight = 164;
const isImageDataUrl = value => typeof value === "string" &&
    (value.startsWith("data:image/png;base64,") || value.startsWith("data:image/jpeg;base64,"));

let rows = [];
let filteredIndices = null;
let searchQuery = "";
let viewMode = "list";
let isPhotoView = true;
let gridCols = 4;
let selected = -1;
let anchorPos = -1;
let selectedSet = new Set();
let generation = 0;
let renderPending = 0;
let rangeSent = "";
let renderedStart = -1;
let renderedEnd = -1;
let renderedCols = 0;
let renderedMode = "";
let moving = false;
let baseStatus = "";
let allowSaveSingle = false;
let filesDisabled = false;
let dragDepth = 0;
const thumbnails = new Map();

function send(type, options = {}) {
    native?.postMessage({ type, ...options });
}

function isGridMode() {
    return isPhotoView && viewMode === "grid";
}

function visualCount() {
    return filteredIndices ? filteredIndices.length : rows.length;
}

function origIndexAt(pos) {
    return filteredIndices ? filteredIndices[pos] : pos;
}

function visualPosOf(orig) {
    if (orig < 0) return -1;
    return filteredIndices ? filteredIndices.indexOf(orig) : orig;
}

function selectedSaveableIndices() {
    const list = [];
    for (const idx of selectedSet) {
        if (rows[idx] && rows[idx][2] !== "folder") list.push(idx);
    }
    list.sort((a, b) => a - b);
    return list;
}

function updateSaveButton() {
    const batch = selectedSaveableIndices();
    if (batch.length > 1) {
        saveLabel.textContent = "批量保存 (" + batch.length + ")";
        saveBtn.disabled = filesDisabled;
    } else {
        saveLabel.textContent = "保存到电脑";
        saveBtn.disabled = !allowSaveSingle;
    }
}

function updateStatusText() {
    const parts = [];
    if (selectedSet.size > 1) parts.push("已选 " + selectedSet.size + " 项");
    if (filteredIndices) parts.push("匹配 " + filteredIndices.length + " / " + rows.length + " 项");
    if (baseStatus) parts.push(baseStatus);
    setText("status", parts.join("  ·  "));
}

function icon(name) {
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("aria-hidden", "true");
    const use = document.createElementNS("http://www.w3.org/2000/svg", "use");
    use.setAttribute("href", "#icon-" + name);
    svg.append(use);
    return svg;
}

function putThumb(box, kind, data) {
    box.classList.toggle("pending", kind === "image" && !data);
    if (!data) {
        box.replaceChildren(icon(kind));
        return;
    }
    if (box.firstElementChild?.src === data) return;
    const image = document.createElement("img");
    image.alt = "";
    image.draggable = false;
    image.src = data;
    box.replaceChildren(image);
}

function makeListRow(pos, origIndex) {
    const [name, detail, kind] = rows[origIndex];
    const row = document.createElement("div");
    row.className = "file-row";
    row.dataset.index = origIndex;
    row.dataset.pos = pos;
    row.id = "file-row-" + origIndex;
    row.setAttribute("role", "row");
    row.setAttribute("aria-rowindex", pos + 2);
    row.setAttribute("aria-selected", selectedSet.has(origIndex));
    const nameCell = document.createElement("div");
    nameCell.className = "file-cell name-cell";
    nameCell.setAttribute("role", "gridcell");
    const box = document.createElement("span");
    box.className = "thumb";
    putThumb(box, kind, thumbnails.get(origIndex));
    const nameText = document.createElement("span");
    nameText.className = "file-name";
    nameText.textContent = name;
    nameText.title = name;
    nameCell.append(box, nameText);
    const detailCell = document.createElement("div");
    detailCell.className = /^\d/.test(detail) ? "file-cell file-detail date" : "file-cell file-detail";
    detailCell.setAttribute("role", "gridcell");
    detailCell.textContent = detail;
    row.append(nameCell, detailCell);
    return row;
}

function makeGridCard(pos, origIndex) {
    const [name, detail, kind] = rows[origIndex];
    const card = document.createElement("div");
    card.className = "grid-card";
    card.dataset.index = origIndex;
    card.dataset.pos = pos;
    card.id = "file-row-" + origIndex;
    card.title = detail ? name + "\n" + detail : name;
    card.setAttribute("role", "gridcell");
    card.setAttribute("aria-selected", selectedSet.has(origIndex));
    const box = document.createElement("div");
    box.className = "thumb grid-thumb";
    putThumb(box, kind, thumbnails.get(origIndex));
    const caption = document.createElement("div");
    caption.className = "grid-name";
    caption.textContent = name;
    card.append(box, caption);
    return card;
}

function updateSelection() {
    for (const node of rowsElement.querySelectorAll("[data-index]")) {
        node.setAttribute("aria-selected", selectedSet.has(Number(node.dataset.index)));
    }
    if (selected >= 0 && byId("file-row-" + selected)) {
        gallery.setAttribute("aria-activedescendant", "file-row-" + selected);
    } else {
        gallery.removeAttribute("aria-activedescendant");
    }
    updateSaveButton();
    updateStatusText();
}

function syncSpaceHeight() {
    const count = visualCount();
    const grid = isGridMode();
    gallery.dataset.view = grid ? "grid" : "list";
    if (grid) {
        const w = scroll.clientWidth;
        if (w > 0) gridCols = Math.max(2, Math.floor((w - 24) / 160));
        rowsElement.style.setProperty("--grid-cols", gridCols);
        rowSpace.style.height = Math.ceil(count / gridCols) * gridRowHeight + "px";
    } else {
        rowSpace.style.height = count * rowHeight + "px";
    }
    gallery.setAttribute("aria-rowcount", count + 1);
}

function render() {
    renderPending = 0;
    if (moving) return;
    const count = visualCount();
    if (!count) {
        renderedStart = renderedEnd = -1;
        rangeSent = "";
        rowSpace.style.height = "0px";
        rowsElement.replaceChildren();
        gallery.removeAttribute("aria-activedescendant");
        return;
    }
    const visible = scroll.clientHeight;
    if (visible <= 0) return;

    const grid = isGridMode();
    const modeKey = grid ? "grid" : "list";
    const cols = grid ? Math.max(2, Math.floor((scroll.clientWidth - 24) / 160)) : 1;
    if (grid && cols !== gridCols) {
        gridCols = cols;
        rowsElement.style.setProperty("--grid-cols", gridCols);
        rowSpace.style.height = Math.ceil(count / gridCols) * gridRowHeight + "px";
    }

    const unitHeight = grid ? gridRowHeight : rowHeight;
    const totalUnits = grid ? Math.ceil(count / cols) : count;
    const offset = scroll.scrollTop;
    const firstUnit = Math.floor(offset / unitHeight);
    const lastUnit = Math.min(totalUnits - 1, Math.ceil((offset + visible) / unitHeight) - 1);
    if (firstUnit > lastUnit) {
        renderedStart = renderedEnd = -1;
        rangeSent = "";
        rowsElement.replaceChildren();
        gallery.removeAttribute("aria-activedescendant");
        return;
    }

    const pad = grid ? 2 : 8;
    const needRebuild = renderedStart < 0 || !rowsElement.childElementCount ||
        renderedMode !== modeKey || renderedCols !== cols ||
        (firstUnit < renderedStart + 1 && renderedStart > 0) ||
        (lastUnit >= renderedEnd - 1 && renderedEnd < totalUnits) ||
        firstUnit >= renderedEnd || lastUnit < renderedStart;

    if (needRebuild) {
        renderedMode = modeKey;
        renderedCols = cols;
        renderedStart = Math.max(0, firstUnit - pad);
        renderedEnd = Math.min(totalUnits, lastUnit + pad + 1);
        const fragment = document.createDocumentFragment();
        if (grid) {
            for (let r = renderedStart; r < renderedEnd; r++) {
                const rowDiv = document.createElement("div");
                rowDiv.className = "grid-row";
                rowDiv.setAttribute("role", "row");
                const startPos = r * cols;
                const endPos = Math.min(count, startPos + cols);
                for (let pos = startPos; pos < endPos; pos++) {
                    rowDiv.append(makeGridCard(pos, origIndexAt(pos)));
                }
                fragment.append(rowDiv);
            }
        } else {
            for (let pos = renderedStart; pos < renderedEnd; pos++) {
                fragment.append(makeListRow(pos, origIndexAt(pos)));
            }
        }
        rowsElement.style.transform = "translateY(" + renderedStart * unitHeight + "px)";
        rowsElement.replaceChildren(fragment);
        updateSelection();
    }

    const firstPos = grid ? firstUnit * cols : firstUnit;
    const lastPos = grid ? Math.min(count - 1, (lastUnit + 1) * cols - 1) : lastUnit;
    if (filteredIndices || grid) {
        const visibleIndices = [];
        for (let pos = firstPos; pos <= lastPos && visibleIndices.length < 120; pos++) {
            visibleIndices.push(origIndexAt(pos));
        }
        const range = "i:" + visibleIndices.join(",");
        if (range !== rangeSent) {
            rangeSent = range;
            send("viewport", { generation, first: firstPos, last: lastPos, indices: visibleIndices });
        }
    } else {
        const range = firstPos + ":" + lastPos;
        if (range !== rangeSent) {
            rangeSent = range;
            send("viewport", { generation, first: firstPos, last: lastPos });
        }
    }
}

function queueRender() {
    if (!renderPending && !moving) renderPending = requestAnimationFrame(render);
}

function applyFilter(query) {
    const normalized = query.trim().toLowerCase();
    searchClear.hidden = !query.length;
    if (normalized === searchQuery) return;
    searchQuery = normalized;
    if (!searchQuery) {
        filteredIndices = null;
    } else {
        const list = [];
        for (let i = 0; i < rows.length; i++) {
            if (rows[i][0].toLowerCase().includes(searchQuery) || rows[i][1].toLowerCase().includes(searchQuery)) {
                list.push(i);
            }
        }
        filteredIndices = list;
    }
    renderedStart = renderedEnd = -1;
    rangeSent = "";
    scroll.scrollTop = 0;
    syncSpaceHeight();
    updateStatusText();
    queueRender();
}

function setViewMode(mode) {
    if (mode !== "list" && mode !== "grid") return;
    if (viewMode === mode) return;
    viewMode = mode;
    viewListBtn.setAttribute("aria-pressed", viewMode === "list");
    viewGridBtn.setAttribute("aria-pressed", viewMode === "grid");
    renderedStart = renderedEnd = -1;
    rangeSent = "";
    scroll.scrollTop = 0;
    syncSpaceHeight();
    queueRender();
}

function receiveRows(message) {
    const soft = Boolean(message.soft);
    const prevScrollTop = soft ? scroll.scrollTop : 0;
    rows = message.rows;
    generation = message.generation;
    selected = -1;
    anchorPos = -1;
    selectedSet.clear();
    if (soft && searchQuery) {
        const list = [];
        for (let i = 0; i < rows.length; i++) {
            if (rows[i][0].toLowerCase().includes(searchQuery)) list.push(i);
        }
        filteredIndices = list;
    } else {
        searchQuery = "";
        filteredIndices = null;
        searchInput.value = "";
        searchClear.hidden = true;
    }
    renderedStart = renderedEnd = -1;
    rangeSent = "";
    thumbnails.clear();
    rowsElement.replaceChildren();
    gallery.removeAttribute("aria-activedescendant");
    syncSpaceHeight();
    scroll.scrollTop = soft ? Math.min(prevScrollTop, Math.max(0, scroll.scrollHeight - scroll.clientHeight)) : 0;
    if (!soft) emptyPreview();
    updateSaveButton();
    updateStatusText();
    queueRender();
}

function receiveThumbs(message) {
    if (message.generation !== generation) return;
    for (const [indexText, image] of Object.entries(message.images)) {
        if (!isImageDataUrl(image)) continue;
        const index = Number(indexText);
        thumbnails.delete(index);
        thumbnails.set(index, image);
        while (thumbnails.size > 384) thumbnails.delete(thumbnails.keys().next().value);
        const thumb = byId("file-row-" + index)?.querySelector(".thumb");
        if (thumb) putThumb(thumb, "image", image);
    }
}

function makeAlbums(message) {
    const fragment = document.createDocumentFragment();
    for (let index = 0; index < message.names.length; index++) {
        const button = document.createElement("button");
        button.type = "button";
        button.dataset.album = index;
        button.title = message.names[index];
        const name = document.createElement("span");
        const number = document.createElement("span");
        name.className = "album-name";
        number.className = "album-count";
        name.textContent = message.names[index];
        number.textContent = message.counts[index];
        button.append(name, number);
        fragment.append(button);
    }
    albumsElement.replaceChildren(fragment);
}

function setText(id, text) {
    const node = byId(id);
    if (node.textContent !== text) node.textContent = text;
}

function emptyPreview() {
    preview.remove();
    preview.removeAttribute("src");
    empty.hidden = false;
}

function showPreview(message) {
    if (message.generation !== generation || message.index !== selected) return;
    if (!isImageDataUrl(message.image)) {
        emptyPreview();
        return;
    }
    preview.src = message.image;
    if (!preview.isConnected) previewStage.append(preview);
    empty.hidden = true;
}

function applyState(message) {
    page.toggleAttribute("data-acrylic", message.acrylic);
    page.toggleAttribute("data-maximized", message.maximized);
    const maximize = document.querySelector('[data-command="maximize"]');
    maximize.title = message.maximized ? "还原窗口" : "最大化";
    maximize.setAttribute("aria-label", maximize.title);
    setText("path", message.title);
    byId("path").title = message.title;
    baseStatus = message.status || "";
    setText("column-detail", message.heading);
    setText("preview-heading", message.previewHeading);
    byId("preview-heading").title = message.previewHeading;
    setText("preview-detail", message.previewTitle);
    byId("preview-detail").hidden = !message.previewTitle;

    const prevPhotoView = isPhotoView;
    isPhotoView = Boolean(message.photoView);
    viewToggle.hidden = !isPhotoView;
    if (prevPhotoView !== isPhotoView) {
        renderedStart = renderedEnd = -1;
        rangeSent = "";
        syncSpaceHeight();
        queueRender();
    }

    if (message.generation === generation && selected !== message.selected) {
        selected = message.selected;
        if (selected >= 0 && !selectedSet.has(selected)) {
            selectedSet.clear();
            selectedSet.add(selected);
            anchorPos = visualPosOf(selected);
        } else if (selected < 0) {
            selectedSet.clear();
            anchorPos = -1;
        }
        updateSelection();
    }
    const fileOnly = rows[selected]?.[2] === "file";
    byId("preview-glyph").setAttribute("href", fileOnly ? "#icon-file" : "#icon-image");
    setText("preview-hint", message.previewTitle ? "" : fileOnly ? "可将文件保存到电脑" : "选择照片进行预览");
    byId("parent").hidden = !message.parent;
    byId("parent").disabled = !message.parentEnabled;
    byId("refresh").disabled = !message.refreshEnabled;
    uploadBtn.disabled = !message.allowUpload;
    byId("copy").disabled = !message.allowCopy;
    byId("open").disabled = !message.allowOpen;
    allowSaveSingle = Boolean(message.allowSave);
    filesDisabled = !message.filesEnabled;
    gallery.setAttribute("aria-disabled", filesDisabled);
    updateSaveButton();
    updateStatusText();

    const root = byId("root");
    const downloads = byId("downloads");
    root.disabled = !message.rootEnabled;
    downloads.disabled = !message.downloadEnabled;
    root.setAttribute("aria-pressed", message.rootCurrent);
    downloads.setAttribute("aria-pressed", message.downloadCurrent);
    for (const button of albumsElement.children) {
        button.disabled = !message.albumsEnabled;
        button.setAttribute("aria-pressed", message.albumActive && Number(button.dataset.album) === message.album);
    }
}

function revealPos(pos) {
    if (pos < 0) return;
    const grid = isGridMode();
    const unit = grid ? Math.floor(pos / gridCols) : pos;
    const h = grid ? gridRowHeight : rowHeight;
    const top = scroll.scrollTop;
    const height = scroll.clientHeight;
    if (unit * h < top) scroll.scrollTop = unit * h;
    else if ((unit + 1) * h > top + height) scroll.scrollTop = (unit + 1) * h - height;
}

function selectOrig(origIndex, reveal = false, mode = "single", posHint = -1) {
    if (filesDisabled || origIndex < 0 || origIndex >= rows.length) return;
    const pos = posHint >= 0 ? posHint : visualPosOf(origIndex);
    if (reveal && pos >= 0) revealPos(pos);

    if (mode === "toggle") {
        if (selectedSet.has(origIndex)) {
            selectedSet.delete(origIndex);
            if (selected === origIndex) {
                const next = selectedSet.size ? [...selectedSet][selectedSet.size - 1] : -1;
                selected = next;
                if (next < 0) emptyPreview();
                else send("select", { generation, index: next });
            }
        } else {
            selectedSet.add(origIndex);
            anchorPos = pos;
            if (selected !== origIndex) {
                emptyPreview();
                selected = origIndex;
                send("select", { generation, index: origIndex });
            }
        }
        updateSelection();
        return;
    }

    if (mode === "range" && pos >= 0) {
        const from = anchorPos >= 0 ? Math.min(anchorPos, pos) : pos;
        const to = anchorPos >= 0 ? Math.max(anchorPos, pos) : pos;
        selectedSet.clear();
        for (let p = from; p <= to; p++) {
            const idx = origIndexAt(p);
            if (idx >= 0) selectedSet.add(idx);
        }
        if (selected !== origIndex) {
            emptyPreview();
            selected = origIndex;
            send("select", { generation, index: origIndex });
        }
        updateSelection();
        return;
    }

    selectedSet.clear();
    selectedSet.add(origIndex);
    anchorPos = pos;
    if (selected === origIndex) {
        updateSelection();
        return;
    }
    emptyPreview();
    selected = origIndex;
    updateSelection();
    send("select", { generation, index: origIndex });
}

searchInput.addEventListener("input", () => applyFilter(searchInput.value));
searchInput.addEventListener("keydown", event => {
    if (event.key === "Escape") {
        event.preventDefault();
        if (searchInput.value) {
            searchInput.value = "";
            applyFilter("");
        }
        gallery.focus({ preventScroll: true });
    }
});
searchClear.addEventListener("click", () => {
    searchInput.value = "";
    applyFilter("");
    searchInput.focus();
});

viewListBtn.addEventListener("click", () => setViewMode("list"));
viewGridBtn.addEventListener("click", () => setViewMode("grid"));

document.addEventListener("pointerdown", event => {
    if (event.button !== 0 || event.target.closest("button, input, .search-box, .view-toggle")) return;
    const resize = event.target.closest("[data-resize]");
    if (resize || event.target.closest("[data-drag]")) {
        event.preventDefault();
        if (resize) send("resize", { hit: Number(resize.dataset.resize) });
        else send("drag");
    }
});
document.addEventListener("dblclick", event => {
    if (!event.target.closest("button, input, .search-box, .view-toggle") && event.target.closest("[data-drag]")) send("maximize");
});
document.addEventListener("click", event => {
    const button = event.target.closest("button");
    if (!button || button.disabled) return;
    if (button.dataset.command === "save") {
        const batch = selectedSaveableIndices();
        if (batch.length > 1) send("save-many", { generation, indices: batch });
        else send("save", { generation });
    } else if (button.dataset.command) {
        send(button.dataset.command, { generation });
    } else if (button.dataset.album !== undefined) {
        send("album", { index: Number(button.dataset.album) });
    }
});

rowsElement.addEventListener("click", event => {
    const item = event.target.closest(".file-row, .grid-card");
    if (!item) return;
    gallery.focus({ preventScroll: true });
    const orig = Number(item.dataset.index);
    const pos = Number(item.dataset.pos);
    const mode = event.shiftKey ? "range" : (event.ctrlKey || event.metaKey) ? "toggle" : "single";
    selectOrig(orig, false, mode, pos);
});
rowsElement.addEventListener("dblclick", event => {
    const item = event.target.closest(".file-row, .grid-card");
    if (item) send("activate", { generation, index: Number(item.dataset.index) });
});

document.addEventListener("keydown", event => {
    const inInput = document.activeElement === searchInput;
    if (event.ctrlKey && !event.altKey && !event.shiftKey) {
        const key = event.key.toLowerCase();
        if (key === "f") {
            event.preventDefault();
            searchInput.focus();
            searchInput.select();
            return;
        }
        if (key === "c" && !inInput && !byId("copy").disabled) {
            event.preventDefault();
            send("copy", { generation });
            return;
        }
        if (key === "a" && !inInput && !filesDisabled && visualCount() > 0) {
            event.preventDefault();
            selectedSet.clear();
            const limit = Math.min(visualCount(), 2000);
            for (let p = 0; p < limit; p++) {
                const idx = origIndexAt(p);
                if (rows[idx] && rows[idx][2] !== "folder") selectedSet.add(idx);
            }
            if (selectedSet.size > 0 && (selected < 0 || !selectedSet.has(selected))) {
                const first = [...selectedSet][0];
                selected = first;
                send("select", { generation, index: first });
            }
            updateSelection();
        }
    }
});

gallery.addEventListener("keydown", event => {
    const count = visualCount();
    if (filesDisabled || !count) return;
    const grid = isGridMode();
    const curPos = visualPosOf(selected);
    const stepRow = grid ? gridCols : 1;
    const pageStep = Math.max(stepRow, Math.floor(scroll.clientHeight / (grid ? gridRowHeight : rowHeight)) * stepRow);
    let nextPos;
    switch (event.key) {
        case "ArrowLeft": if (!grid) return; nextPos = curPos - 1; break;
        case "ArrowRight": if (!grid) return; nextPos = curPos + 1; break;
        case "ArrowUp": nextPos = curPos < 0 ? 0 : curPos - stepRow; break;
        case "ArrowDown": nextPos = curPos < 0 ? 0 : curPos + stepRow; break;
        case "PageUp": nextPos = curPos - pageStep; break;
        case "PageDown": nextPos = curPos + pageStep; break;
        case "Home": nextPos = 0; break;
        case "End": nextPos = count - 1; break;
        case "Enter":
            if (selected >= 0) send("activate", { generation, index: selected });
            event.preventDefault();
            return;
        default: return;
    }
    event.preventDefault();
    const clamped = Math.max(0, Math.min(count - 1, nextPos));
    selectOrig(origIndexAt(clamped), true, event.shiftKey ? "range" : "single", clamped);
});

albumsElement.addEventListener("keydown", event => {
    const button = event.target.closest("button[data-album]");
    if (!button) return;
    let next;
    switch (event.key) {
        case "ArrowUp": next = button.previousElementSibling; break;
        case "ArrowDown": next = button.nextElementSibling; break;
        case "Home": next = albumsElement.firstElementChild; break;
        case "End": next = albumsElement.lastElementChild; break;
        default: return;
    }
    event.preventDefault();
    next?.focus();
    next?.click();
});

document.addEventListener("dragenter", event => {
    if (!event.dataTransfer?.types?.includes("Files") || uploadBtn.disabled) return;
    event.preventDefault();
    dragDepth++;
    dropOverlay.hidden = false;
});
document.addEventListener("dragover", event => {
    if (!event.dataTransfer?.types?.includes("Files") || uploadBtn.disabled) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = "copy";
});
document.addEventListener("dragleave", () => {
    if (dragDepth > 0) dragDepth--;
    if (dragDepth === 0) dropOverlay.hidden = true;
});
document.addEventListener("drop", event => {
    dragDepth = 0;
    dropOverlay.hidden = true;
    if (!event.dataTransfer?.files?.length || uploadBtn.disabled) return;
    event.preventDefault();
    if (typeof native?.postMessageWithAdditionalObjects === "function") {
        native.postMessageWithAdditionalObjects({ type: "drop-files" }, [...event.dataTransfer.files]);
    }
});

function smoothWheel(element) {
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    let frame = 0, position = 0, target = 0, velocity = 0, lastAt = 0;
    function stop() {
        cancelAnimationFrame(frame);
        frame = 0;
        velocity = 0;
    }
    function advance(now) {
        const elapsed = Math.min(.06, (now - lastAt) / 1000);
        lastAt = now;
        const distance = position - target;
        const slope = velocity + 20 * distance;
        const decay = Math.exp(-20 * elapsed);
        position = target + (distance + slope * elapsed) * decay;
        velocity = (velocity - 20 * slope * elapsed) * decay;
    }
    function draw(now) {
        if (moving) { stop(); return; }
        advance(now);
        if (Math.abs(position - target) < .45 && Math.abs(velocity) < 8) {
            element.scrollTop = target;
            stop();
        } else {
            element.scrollTop = position;
            frame = requestAnimationFrame(draw);
        }
    }
    element.addEventListener("pointerdown", stop);
    element.addEventListener("wheel", event => {
        if (reduce.matches || moving || event.ctrlKey || Math.abs(event.deltaX) > Math.abs(event.deltaY)) return;
        const maximum = element.scrollHeight - element.clientHeight;
        if (maximum <= 0 || !event.deltaY) return;
        event.preventDefault();
        const delta = event.deltaY * (event.deltaMode === 1 ? rowHeight : event.deltaMode === 2 ? element.clientHeight : 1);
        const now = performance.now();
        if (frame) {
            advance(now);
            if ((target - position) * delta < 0) { target = position; velocity = 0; }
        } else position = target = element.scrollTop;
        target = Math.min(maximum, Math.max(0, target + delta));
        lastAt = now;
        if (!frame && target !== position) frame = requestAnimationFrame(draw);
    }, { passive: false });
    return stop;
}

const stopFileScroll = smoothWheel(scroll);
const stopAlbumsScroll = smoothWheel(albumsElement);

let splitDrag = null;
let splitFrame = 0;
let desiredWidth;
function splitLimits() {
    return { maximum: Math.max(228, panels.clientWidth - 240), current: splitter.nextElementSibling.getBoundingClientRect().width };
}
function previewWidth(width, maximum) {
    const bounded = Math.max(228, Math.min(maximum, width));
    panels.style.setProperty("--custom-preview", bounded + "px");
    splitter.setAttribute("aria-valuenow", Math.round(bounded));
}
splitter.addEventListener("pointerdown", event => {
    if (event.button !== 0) return;
    const { maximum, current } = splitLimits();
    splitDrag = { x: event.clientX, current, maximum };
    splitter.setPointerCapture(event.pointerId);
});
splitter.addEventListener("pointermove", event => {
    if (!splitDrag) return;
    desiredWidth = splitDrag.current + splitDrag.x - event.clientX;
    if (!splitFrame) splitFrame = requestAnimationFrame(() => {
        splitFrame = 0;
        if (splitDrag) previewWidth(desiredWidth, splitDrag.maximum);
    });
});
splitter.addEventListener("pointerup", event => {
    if (splitDrag) previewWidth(splitDrag.current + splitDrag.x - event.clientX, splitDrag.maximum);
});
splitter.addEventListener("lostpointercapture", () => { splitDrag = null; });
splitter.addEventListener("keydown", event => {
    if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
    const { maximum, current } = splitLimits();
    const width = event.key === "Home" ? 228 : event.key === "End" ? maximum :
        current + (event.key === "ArrowLeft" ? 16 : -16);
    event.preventDefault();
    previewWidth(width, maximum);
});
const compact = matchMedia("(max-width: 1019px)");
compact.addEventListener("change", () => panels.style.removeProperty("--custom-preview"));
new ResizeObserver(() => {
    if (panels.clientWidth <= 0) return;
    const { maximum, current } = splitLimits();
    if (current > maximum) previewWidth(maximum, maximum);
    splitter.setAttribute("aria-valuemax", maximum);
    splitter.setAttribute("aria-valuenow", Math.round(Math.min(maximum, current)));
}).observe(panels);

scroll.addEventListener("scroll", queueRender, { passive: true });
new ResizeObserver(queueRender).observe(scroll);
window.addEventListener("resize", queueRender);
document.addEventListener("visibilitychange", () => {
    if (!document.hidden) queueRender();
});
native?.addEventListener("message", ({ data: message }) => {
    switch (message.type) {
        case "brand": {
            const mark = document.createElement("img");
            mark.alt = "";
            mark.width = mark.height = 34;
            mark.src = message.image;
            byId("brand-slot")?.replaceWith(mark);
            break;
        }
        case "albums": makeAlbums(message); break;
        case "rows":
            stopFileScroll();
            receiveRows(message);
            break;
        case "thumbnails": receiveThumbs(message); break;
        case "preview": showPreview(message); break;
        case "state": applyState(message); break;
        case "moving":
            moving = message.active;
            if (moving) {
                stopFileScroll();
                stopAlbumsScroll();
            } else queueRender();
            break;
    }
});
send("ready");
