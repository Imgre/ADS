(() => {
    "use strict";

    const root = document.querySelector("[data-architecture-dashboard]");
    if (!root) return;

    const statusUrl = root.dataset.statusUrl;
    const pollInterval = Math.max(3000, Number(root.dataset.pollInterval) || 5000);
    const pollState = root.querySelector("[data-poll-state]");
    const updatedAt = root.querySelector("[data-architecture-updated]");
    const activityList = root.querySelector("[data-architecture-activity]");
    const graph = root.querySelector("[data-trace-graph]");
    const routeTitle = root.querySelector("[data-route-title]");
    const routeSummary = root.querySelector("[data-route-summary]");
    const routeCounter = root.querySelector("[data-route-counter]");
    const stepLayer = root.querySelector("[data-step-layer]");
    const stepTechnology = root.querySelector("[data-step-technology]");
    const stepTitle = root.querySelector("[data-step-title]");
    const stepDescription = root.querySelector("[data-step-description]");
    const stepTechnical = root.querySelector("[data-step-technical]");
    const playButton = root.querySelector("[data-route-play]");
    const previousButton = root.querySelector("[data-route-previous]");
    const nextButton = root.querySelector("[data-route-next]");
    const replayButton = root.querySelector("[data-route-replay]");
    const zoomInButton = root.querySelector("[data-trace-zoom-in]");
    const zoomOutButton = root.querySelector("[data-trace-zoom-out]");
    const zoomResetButton = root.querySelector("[data-trace-zoom-reset]");
    const zoomLevel = root.querySelector("[data-trace-zoom-level]");
    const nodeWidth = 260;
    const nodeHeight = 112;
    const svgNamespace = "http://www.w3.org/2000/svg";

    let traceCatalog = {};
    let currentTrace = null;
    let currentActivity = null;
    let sceneGroup = null;
    let activeStepIndex = 0;
    let playbackTimer = null;
    let firstLoad = true;
    let lastActivitySignature = null;
    let zoom = 1;
    let panX = 0;
    let panY = 0;
    let dragState = null;
    let refreshTimer = null;
    let refreshInProgress = false;

    const stateLabels = {
        online: "Доступен",
        offline: "Недоступен",
        warning: "Проверить"
    };

    function setPollState(label, state) {
        if (!pollState) return;
        pollState.textContent = label;
        pollState.dataset.state = state;
    }

    function formatUtc(value) {
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return "Время неизвестно";
        return new Intl.DateTimeFormat("ru-RU", {
            day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit",
            timeZone: "UTC"
        }).format(date) + " UTC";
    }

    function updateComponentStatus(key, component) {
        const badge = root.querySelector(`[data-status-for="${key}"]`);
        const detail = root.querySelector(`[data-status-detail-for="${key}"]`);
        if (!badge || !component) return;

        const state = Object.hasOwn(stateLabels, component.state) ? component.state : "warning";
        badge.dataset.state = state;
        badge.textContent = component.label || stateLabels[state];
        badge.title = component.detail || "";
        if (detail) detail.textContent = component.detail || "";
    }

    function svgElement(name, attributes = {}) {
        const element = document.createElementNS(svgNamespace, name);
        for (const [key, value] of Object.entries(attributes)) element.setAttribute(key, String(value));
        return element;
    }

    function gridPosition(index) {
        const row = Math.floor(index / 3);
        const slot = index % 3;
        const column = row % 2 === 0 ? slot : 2 - slot;
        return { x: 35 + column * 330, y: 38 + row * 182 };
    }

    function edgeGeometry(from, to) {
        const fromCenterX = from.x + nodeWidth / 2;
        const toCenterX = to.x + nodeWidth / 2;
        const fromCenterY = from.y + nodeHeight / 2;
        const toCenterY = to.y + nodeHeight / 2;

        if (Math.abs(fromCenterY - toCenterY) < 1) {
            const forward = toCenterX > fromCenterX;
            return {
                startX: forward ? from.x + nodeWidth : from.x,
                startY: fromCenterY,
                endX: forward ? to.x : to.x + nodeWidth,
                endY: toCenterY,
                labelX: (fromCenterX + toCenterX) / 2,
                labelY: fromCenterY - 12
            };
        }

        return {
            startX: fromCenterX,
            startY: from.y + nodeHeight,
            endX: toCenterX,
            endY: to.y,
            labelX: (fromCenterX + toCenterX) / 2 + 28,
            labelY: (from.y + nodeHeight + to.y) / 2
        };
    }

    function applyZoom() {
        if (sceneGroup) sceneGroup.setAttribute("transform", `translate(${panX} ${panY}) scale(${zoom})`);
        if (zoomLevel) zoomLevel.textContent = `${Math.round(zoom * 100)}%`;
        const hasTrace = Boolean(currentTrace);
        if (zoomInButton) zoomInButton.disabled = !hasTrace || zoom >= 1.8;
        if (zoomOutButton) zoomOutButton.disabled = !hasTrace || zoom <= 0.7;
        if (zoomResetButton) zoomResetButton.disabled = !hasTrace || (zoom === 1 && panX === 0 && panY === 0);
    }

    function resetZoom() {
        zoom = 1;
        panX = 0;
        panY = 0;
        applyZoom();
    }

    function zoomAt(clientX, clientY, factor) {
        if (!currentTrace || !graph) return;
        const rect = graph.getBoundingClientRect();
        const svgX = ((clientX - rect.left) / rect.width) * 1000;
        const svgY = ((clientY - rect.top) / rect.height) * 575;
        const worldX = (svgX - panX) / zoom;
        const worldY = (svgY - panY) / zoom;
        const nextZoom = Math.max(0.7, Math.min(1.8, zoom * factor));
        panX = svgX - worldX * nextZoom;
        panY = svgY - worldY * nextZoom;
        zoom = nextZoom;
        applyZoom();
    }

    function clearGraph() {
        if (!graph) return;
        const definitions = graph.querySelector("defs");
        graph.replaceChildren(definitions || svgElement("defs"));
        sceneGroup = svgElement("g", { "data-trace-layer": "" });
        graph.append(sceneGroup);
    }

    function renderTrace(trace) {
        if (!graph || !trace || !Array.isArray(trace.steps) || trace.steps.length === 0) return;
        clearGraph();
        resetZoom();

        const positions = trace.steps.map((_, index) => gridPosition(index));
        const edgesGroup = svgElement("g", { class: "architecture-trace-edges" });
        const labelsGroup = svgElement("g", { class: "architecture-trace-edge-labels" });
        const nodesGroup = svgElement("g", { class: "architecture-trace-nodes" });

        for (let index = 0; index < trace.steps.length - 1; index += 1) {
            const geometry = edgeGeometry(positions[index], positions[index + 1]);
            const path = svgElement("path", {
                d: `M ${geometry.startX} ${geometry.startY} L ${geometry.endX} ${geometry.endY}`,
                class: "architecture-trace-edge",
                "data-edge-index": index,
                "marker-end": "url(#trace-arrow-muted)"
            });
            edgesGroup.append(path);

            const transferLabel = trace.steps[index].transferLabel;
            if (transferLabel) {
                const label = svgElement("text", {
                    x: geometry.labelX,
                    y: geometry.labelY,
                    class: "architecture-trace-edge-label",
                    "text-anchor": "middle"
                });
                label.textContent = transferLabel;
                labelsGroup.append(label);
            }
        }

        trace.steps.forEach((step, index) => {
            const position = positions[index];
            const group = svgElement("g", {
                class: "architecture-trace-node",
                transform: `translate(${position.x} ${position.y})`,
                tabindex: "0",
                role: "button",
                "aria-label": `Шаг ${index + 1}: ${step.title}. ${step.subtitle}`,
                "aria-pressed": "false",
                "data-step-index": index
            });
            const rect = svgElement("rect", {
                x: 0, y: 0, width: nodeWidth, height: nodeHeight, rx: 12, ry: 12
            });
            const layer = svgElement("text", { x: 14, y: 21, class: "architecture-trace-node-layer" });
            layer.textContent = step.layer || "КОМПОНЕНТ";
            const title = svgElement("text", { x: 14, y: 51, class: "architecture-trace-node-title" });
            title.textContent = step.title || "Этап обработки";
            const subtitle = svgElement("text", { x: 14, y: 82, class: "architecture-trace-node-subtitle" });
            subtitle.textContent = step.subtitle || "";
            const number = svgElement("text", { x: nodeWidth - 14, y: 21, class: "architecture-trace-node-number", "text-anchor": "end" });
            number.textContent = String(index + 1).padStart(2, "0");
            group.append(rect, layer, title, subtitle, number);

            group.addEventListener("click", () => {
                stopPlayback();
                setActiveStep(index);
            });
            group.addEventListener("keydown", event => {
                if (event.key === "Enter" || event.key === " ") {
                    event.preventDefault();
                    stopPlayback();
                    setActiveStep(index);
                }
            });
            nodesGroup.append(group);
        });

        sceneGroup.append(edgesGroup, labelsGroup, nodesGroup);
        graph.setAttribute("aria-label", `Маршрут: ${trace.title}. ${trace.steps.length} последовательных этапов.`);
        setActiveStep(0);
        applyZoom();
    }

    function updateActivitySelection() {
        if (!activityList) return;
        for (const button of activityList.querySelectorAll("[data-activity-key]")) {
            const selected = button.dataset.activityKey === currentActivity?.key;
            button.classList.toggle("is-selected", selected);
            button.setAttribute("aria-pressed", String(selected));
        }
    }

    function setActiveStep(index) {
        if (!currentTrace || !Array.isArray(currentTrace.steps) || currentTrace.steps.length === 0) return;
        activeStepIndex = Math.max(0, Math.min(index, currentTrace.steps.length - 1));
        const step = currentTrace.steps[activeStepIndex];

        for (const node of graph.querySelectorAll("[data-step-index]")) {
            const nodeIndex = Number(node.dataset.stepIndex);
            node.classList.toggle("is-current", nodeIndex === activeStepIndex);
            node.classList.toggle("is-complete", nodeIndex < activeStepIndex);
            node.setAttribute("aria-pressed", String(nodeIndex === activeStepIndex));
        }
        for (const edge of graph.querySelectorAll("[data-edge-index]")) {
            const edgeIndex = Number(edge.dataset.edgeIndex);
            edge.classList.toggle("is-complete", edgeIndex < activeStepIndex);
            edge.classList.toggle("is-current", edgeIndex === activeStepIndex && activeStepIndex < currentTrace.steps.length - 1);
        }

        if (stepLayer) stepLayer.textContent = step.layer || "ШАГ МАРШРУТА";
        if (stepTechnology) stepTechnology.textContent = step.subtitle || "";
        if (stepTitle) stepTitle.textContent = step.title || "Этап обработки";
        if (stepDescription) stepDescription.textContent = step.description || "";
        if (stepTechnical) {
            stepTechnical.textContent = step.technicalDetail || "";
            stepTechnical.hidden = !step.technicalDetail;
        }
        if (routeCounter) routeCounter.textContent = `Шаг ${activeStepIndex + 1} из ${currentTrace.steps.length}`;
        if (previousButton) previousButton.disabled = activeStepIndex === 0;
        if (nextButton) nextButton.disabled = activeStepIndex >= currentTrace.steps.length - 1;
        updatePlaybackButton();
    }

    function updatePlaybackButton() {
        if (!playButton) return;
        playButton.textContent = playbackTimer === null ? "▶ Воспроизвести" : "Ⅱ Пауза";
        playButton.disabled = !currentTrace || currentTrace.steps.length < 2;
        if (replayButton) replayButton.disabled = !currentTrace;
    }

    function stopPlayback() {
        if (playbackTimer !== null) {
            window.clearInterval(playbackTimer);
            playbackTimer = null;
        }
        updatePlaybackButton();
    }

    function startPlayback() {
        if (!currentTrace || currentTrace.steps.length < 2) return;
        if (playbackTimer !== null) {
            stopPlayback();
            return;
        }
        if (activeStepIndex >= currentTrace.steps.length - 1) setActiveStep(0);
        updatePlaybackButton();
        playbackTimer = window.setInterval(() => {
            if (activeStepIndex >= currentTrace.steps.length - 1) {
                stopPlayback();
                if (routeCounter) routeCounter.textContent = `Маршрут завершён · ${currentTrace.steps.length} шагов`;
                return;
            }
            setActiveStep(activeStepIndex + 1);
        }, 1050);
        updatePlaybackButton();
    }

    function selectActivity(activity) {
        const trace = traceCatalog[activity.traceKey];
        if (!trace || !Array.isArray(trace.steps) || trace.steps.length === 0) return;
        stopPlayback();
        currentActivity = activity;
        currentTrace = trace;
        if (routeTitle) routeTitle.textContent = `${trace.title} · ${activity.title}`;
        if (routeSummary) {
            const detail = activity.detail ? ` ${activity.detail}.` : "";
            routeSummary.textContent = `${trace.summary}${detail} Событие: ${formatUtc(activity.occurredAtUtc)}.`;
        }
        if (routeCounter) routeCounter.textContent = `Шаг 1 из ${trace.steps.length}`;
        if (playButton) playButton.disabled = trace.steps.length < 2;
        if (previousButton) previousButton.disabled = true;
        if (nextButton) nextButton.disabled = false;
        if (replayButton) replayButton.disabled = false;
        if (zoomInButton) zoomInButton.disabled = false;
        if (zoomOutButton) zoomOutButton.disabled = false;
        if (zoomResetButton) zoomResetButton.disabled = false;
        renderTrace(trace);
        updateActivitySelection();
    }

    function renderActivities(items) {
        if (!activityList) return;
        const safeItems = Array.isArray(items) ? items : [];
        const signature = safeItems.map(item => [item.key, item.title, item.detail, item.occurredAtUtc, item.traceKey].join("~")).join("|");
        if (signature === lastActivitySignature) {
            updateActivitySelection();
            return;
        }
        lastActivitySignature = signature;
        activityList.replaceChildren();

        if (safeItems.length === 0) {
            const empty = document.createElement("li");
            empty.className = "architecture-activity-empty";
            empty.textContent = "Событий пока нет. Создайте вызов или выполните аналитическую операцию — здесь появится история.";
            activityList.append(empty);
            return;
        }

        for (const item of safeItems) {
            const row = document.createElement("li");
            row.className = "architecture-activity-item";
            const button = document.createElement("button");
            button.type = "button";
            button.className = "architecture-activity-select";
            button.dataset.activityKey = typeof item.key === "string" ? item.key : "";
            const routeAvailable = typeof item.traceKey === "string" &&
                Array.isArray(traceCatalog[item.traceKey]?.steps) &&
                traceCatalog[item.traceKey].steps.length > 0;
            button.disabled = !routeAvailable;
            button.setAttribute("aria-pressed", "false");
            const content = document.createElement("span");
            content.className = "architecture-activity-content";
            const title = document.createElement("strong");
            title.textContent = item.title || "Событие системы";
            const detail = document.createElement("span");
            detail.textContent = item.detail || "Без дополнительных сведений";
            content.append(title, detail);
            const time = document.createElement("time");
            time.textContent = formatUtc(item.occurredAtUtc);
            time.dateTime = item.occurredAtUtc || "";
            const action = document.createElement("span");
            action.className = "architecture-activity-open";
            action.textContent = routeAvailable ? "Показать маршрут →" : "Маршрут недоступен";
            button.append(content, time, action);
            button.addEventListener("click", () => selectActivity(item));
            row.append(button);
            activityList.append(row);
        }

        updateActivitySelection();
        if (firstLoad && !currentActivity && safeItems.length > 0) {
            const latest = safeItems.find(item => traceCatalog[item.traceKey]);
            if (latest) selectActivity(latest);
        }
    }

    function renderActivityLoadError() {
        if (!activityList || lastActivitySignature !== null) return;
        const error = document.createElement("li");
        error.className = "architecture-activity-empty";
        error.textContent = "Не удалось загрузить историю действий. Проверьте подключение и обновите страницу.";
        activityList.replaceChildren(error);
    }

    function renderStatuses(components) {
        for (const key of ["web", "database", "analytics"]) updateComponentStatus(key, components?.[key]);
    }

    function getSvgPoint(clientX, clientY) {
        const rect = graph.getBoundingClientRect();
        return {
            x: ((clientX - rect.left) / rect.width) * 1000,
            y: ((clientY - rect.top) / rect.height) * 575
        };
    }

    graph?.addEventListener("wheel", event => {
        if (!currentTrace) return;
        event.preventDefault();
        zoomAt(event.clientX, event.clientY, event.deltaY < 0 ? 1.12 : 1 / 1.12);
    }, { passive: false });

    graph?.addEventListener("pointerdown", event => {
        if (!currentTrace || event.target.closest?.("[data-step-index]")) return;
        if (event.button !== 0) return;
        const point = getSvgPoint(event.clientX, event.clientY);
        dragState = { pointerId: event.pointerId, x: point.x, y: point.y, panX, panY, moved: false };
        graph.setPointerCapture(event.pointerId);
        graph.classList.add("is-panning");
    });

    graph?.addEventListener("pointermove", event => {
        if (!dragState || dragState.pointerId !== event.pointerId) return;
        const point = getSvgPoint(event.clientX, event.clientY);
        const deltaX = point.x - dragState.x;
        const deltaY = point.y - dragState.y;
        if (Math.abs(deltaX) + Math.abs(deltaY) > 2) dragState.moved = true;
        panX = dragState.panX + deltaX;
        panY = dragState.panY + deltaY;
        applyZoom();
    });

    function finishPan(event) {
        if (!dragState || dragState.pointerId !== event.pointerId) return;
        if (graph.hasPointerCapture(event.pointerId)) graph.releasePointerCapture(event.pointerId);
        dragState = null;
        graph.classList.remove("is-panning");
    }
    graph?.addEventListener("pointerup", finishPan);
    graph?.addEventListener("pointercancel", finishPan);

    playButton?.addEventListener("click", startPlayback);
    previousButton?.addEventListener("click", () => {
        stopPlayback();
        setActiveStep(activeStepIndex - 1);
    });
    nextButton?.addEventListener("click", () => {
        stopPlayback();
        setActiveStep(activeStepIndex + 1);
    });
    replayButton?.addEventListener("click", () => {
        stopPlayback();
        setActiveStep(0);
        startPlayback();
    });
    zoomInButton?.addEventListener("click", () => {
        const rect = graph.getBoundingClientRect();
        zoomAt(rect.left + rect.width / 2, rect.top + rect.height / 2, 1.15);
    });
    zoomOutButton?.addEventListener("click", () => {
        const rect = graph.getBoundingClientRect();
        zoomAt(rect.left + rect.width / 2, rect.top + rect.height / 2, 1 / 1.15);
    });
    zoomResetButton?.addEventListener("click", resetZoom);

    async function refresh() {
        if (!root.isConnected || refreshInProgress) return;
        refreshInProgress = true;
        setPollState("Получение данных…", "warning");

        try {
            if (!statusUrl) throw new Error("Architecture status URL is not configured.");

            const response = await fetch(statusUrl, {
                method: "GET",
                headers: { Accept: "application/json" },
                credentials: "same-origin",
                cache: "no-store"
            });
            if (!response.ok) throw new Error(`Status endpoint returned ${response.status}.`);

            const payload = await response.json();
            if (!payload || typeof payload !== "object" || !payload.components || !payload.traces) {
                throw new Error("Architecture status payload has an unexpected shape.");
            }

            traceCatalog = payload.traces;
            renderStatuses(payload.components);
            renderActivities(payload.activities);
            firstLoad = false;

            if (updatedAt) updatedAt.textContent = `Обновлено: ${formatUtc(payload.checkedAtUtc)}`;
            setPollState("Обновляется автоматически", "online");
        } catch (error) {
            setPollState("Нет данных мониторинга", "offline");
            updateComponentStatus("web", {
                state: "online",
                label: "Доступен",
                detail: "Страница открыта; endpoint мониторинга не ответил."
            });
            updateComponentStatus("database", {
                state: "warning",
                label: "Не проверена",
                detail: "Не удалось получить результат проверки базы данных."
            });
            updateComponentStatus("analytics", {
                state: "warning",
                label: "Не проверен",
                detail: "Не удалось получить результат проверки FastAPI."
            });
            renderActivityLoadError();
            console.error("Не удалось обновить состояние архитектуры.", error);
        } finally {
            refreshInProgress = false;
            if (root.isConnected) refreshTimer = window.setTimeout(refresh, pollInterval);
        }
    }

    window.addEventListener("pagehide", () => {
        if (refreshTimer !== null) window.clearTimeout(refreshTimer);
        stopPlayback();
    }, { once: true });

    refresh();
})();
