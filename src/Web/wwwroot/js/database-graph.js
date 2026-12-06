(() => {
    "use strict";

    const root = document.querySelector("[data-database-graph]");
    if (!root) return;

    const svg = root.querySelector("[data-graph-svg]");
    const viewport = root.querySelector("[data-graph-viewport]");
    const nodes = [...root.querySelectorAll("[data-graph-node]")];
    const edges = [...root.querySelectorAll("[data-graph-edge]")];
    const details = [...root.querySelectorAll("[data-node-details]")];
    if (!svg || !viewport || nodes.length === 0) return;

    const viewBox = svg.viewBox.baseVal;
    const minScale = 0.65;
    const maxScale = 2.2;
    let scale = 1;
    let translateX = 0;
    let translateY = 0;
    let drag = null;
    let suppressNextClick = false;

    function applyTransform() {
        viewport.setAttribute("transform", `translate(${translateX} ${translateY}) scale(${scale})`);
        const zoomLevel = root.querySelector("[data-graph-zoom-level]");
        if (zoomLevel) zoomLevel.textContent = `${Math.round(scale * 100)}%`;
    }

    function svgPoint(clientX, clientY) {
        const rect = svg.getBoundingClientRect();
        return {
            x: ((clientX - rect.left) / rect.width) * viewBox.width,
            y: ((clientY - rect.top) / rect.height) * viewBox.height
        };
    }

    function zoomAt(factor, clientX, clientY) {
        const point = svgPoint(clientX, clientY);
        const graphX = (point.x - translateX) / scale;
        const graphY = (point.y - translateY) / scale;
        const nextScale = Math.min(maxScale, Math.max(minScale, scale * factor));
        if (nextScale === scale) return;
        scale = nextScale;
        translateX = point.x - graphX * scale;
        translateY = point.y - graphY * scale;
        applyTransform();
    }

    function zoomAtCenter(factor) {
        const rect = svg.getBoundingClientRect();
        zoomAt(factor, rect.left + rect.width / 2, rect.top + rect.height / 2);
    }

    function selectNode(tableName) {
        const selected = nodes.find(node => node.dataset.table === tableName);
        if (!selected) return;

        for (const node of nodes) {
            const active = node === selected;
            node.classList.toggle("is-selected", active);
            node.setAttribute("aria-pressed", active ? "true" : "false");
        }

        for (const edge of edges) {
            const related = edge.dataset.source === tableName || edge.dataset.target === tableName;
            edge.classList.toggle("is-related", related);
        }

        for (const panel of details) {
            panel.hidden = panel.dataset.nodeDetails !== tableName;
        }
    }

    root.addEventListener("click", event => {
        const node = event.target.closest("[data-graph-node]");
        if (!node) return;
        event.preventDefault();
        if (suppressNextClick) {
            suppressNextClick = false;
            return;
        }
        selectNode(node.dataset.table);
    });

    root.addEventListener("keydown", event => {
        const node = event.target.closest?.("[data-graph-node]");
        if (!node || (event.key !== "Enter" && event.key !== " ")) return;
        event.preventDefault();
        selectNode(node.dataset.table);
    });

    svg.addEventListener("pointerdown", event => {
        if (event.button !== 0 || event.target.closest("[data-graph-node]")) return;
        const point = svgPoint(event.clientX, event.clientY);
        drag = { pointerId: event.pointerId, x: point.x, y: point.y, moved: false };
        svg.setPointerCapture(event.pointerId);
        svg.classList.add("is-panning");
    });

    svg.addEventListener("pointermove", event => {
        if (!drag || drag.pointerId !== event.pointerId) return;
        const point = svgPoint(event.clientX, event.clientY);
        const dx = point.x - drag.x;
        const dy = point.y - drag.y;
        if (Math.abs(dx) + Math.abs(dy) > 2) drag.moved = true;
        translateX += dx;
        translateY += dy;
        drag.x = point.x;
        drag.y = point.y;
        applyTransform();
    });

    function finishDrag(event) {
        if (!drag || drag.pointerId !== event.pointerId) return;
        if (drag.moved) {
            suppressNextClick = true;
            window.setTimeout(() => { suppressNextClick = false; }, 0);
        }
        drag = null;
        svg.classList.remove("is-panning");
    }

    svg.addEventListener("pointerup", finishDrag);
    svg.addEventListener("pointercancel", finishDrag);
    svg.addEventListener("lostpointercapture", () => {
        drag = null;
        svg.classList.remove("is-panning");
    });

    svg.addEventListener("wheel", event => {
        event.preventDefault();
        zoomAt(event.deltaY < 0 ? 1.12 : 0.89, event.clientX, event.clientY);
    }, { passive: false });

    root.querySelector("[data-graph-zoom-in]")?.addEventListener("click", () => zoomAtCenter(1.15));
    root.querySelector("[data-graph-zoom-out]")?.addEventListener("click", () => zoomAtCenter(0.87));
    root.querySelector("[data-graph-reset]")?.addEventListener("click", () => {
        scale = 1;
        translateX = 0;
        translateY = 0;
        applyTransform();
    });

    const initiallySelected = nodes.find(node => node.classList.contains("is-selected")) || nodes[0];
    selectNode(initiallySelected.dataset.table);
    applyTransform();
})();
