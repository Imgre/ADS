(() => {
    "use strict";

    const root = document.querySelector("[data-architecture-dashboard]");
    if (!root) return;

    const statusUrl = root.dataset.statusUrl;
    const pollInterval = Math.max(3000, Number(root.dataset.pollInterval) || 5000);
    const pollState = root.querySelector("[data-poll-state]");
    const updatedAt = root.querySelector("[data-architecture-updated]");
    const activityList = root.querySelector("[data-architecture-activity]");
    const detailTitle = root.querySelector("[data-component-detail-title]");
    const detailDescription = root.querySelector("[data-component-detail-description]");
    const nodes = [...root.querySelectorAll("[data-component]")];

    let previousEventKeys = null;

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
        const node = root.querySelector(`[data-component="${key}"]`);
        const badge = root.querySelector(`[data-status-for="${key}"]`);
        if (!node || !badge || !component) return;

        const state = Object.hasOwn(stateLabels, component.state) ? component.state : "warning";
        node.dataset.state = state;
        badge.dataset.state = state;
        badge.textContent = component.label || stateLabels[state];
        badge.title = component.detail || "";
    }

    function highlightFlow(item) {
        const flowsByType = {
            call: ["browser-web", "web-database"],
            assignment: ["browser-web", "web-database"],
            completion: ["browser-web", "web-database"],
            forecast: ["browser-web", "web-analytics", "web-database"],
            optimization: ["browser-web", "web-analytics", "web-database"],
            "optimization-applied": ["browser-web", "web-database"]
        };
        const componentKeys = item.type === "call" || item.type === "assignment" || item.type === "completion"
            ? ["web", "database"]
            : item.type === "forecast" || item.type === "optimization"
                ? ["web", "analytics", "database"]
                : ["web", "database"];

        for (const key of componentKeys) {
            const node = root.querySelector(`[data-component="${key}"]`);
            if (!node) continue;
            node.classList.remove("is-active");
            void node.offsetWidth;
            node.classList.add("is-active");
            window.setTimeout(() => node.classList.remove("is-active"), 1500);
        }

        for (const flow of flowsByType[item.type] || []) {
            const path = root.querySelector(`[data-flow="${flow}"]`);
            if (!path) continue;
            path.classList.remove("is-active");
            void path.getBoundingClientRect();
            path.classList.add("is-active");
            window.setTimeout(() => path.classList.remove("is-active"), 1500);
        }
    }

    function renderActivities(items) {
        if (!activityList) return;
        activityList.replaceChildren();
        const safeItems = Array.isArray(items) ? items : [];
        const currentKeys = new Set(safeItems.map(item => item.key).filter(key => typeof key === "string"));
        if (previousEventKeys !== null) {
            for (const item of safeItems) {
                if (typeof item.key === "string" && !previousEventKeys.has(item.key)) highlightFlow(item);
            }
        }
        previousEventKeys = new Set([...(previousEventKeys || []), ...currentKeys]);

        if (safeItems.length === 0) {
            const empty = document.createElement("li");
            empty.className = "architecture-activity-empty";
            empty.textContent = "Событий пока нет. Новые действия будут отображаться здесь.";
            activityList.append(empty);
            return;
        }

        for (const item of safeItems) {
            const row = document.createElement("li");
            row.dataset.eventType = typeof item.type === "string" ? item.type : "event";

            const content = document.createElement("div");
            content.className = "architecture-activity-content";
            const title = document.createElement("strong");
            title.textContent = item.title || "Событие системы";
            content.append(title);
            if (item.detail) {
                const detail = document.createElement("span");
                detail.textContent = item.detail;
                content.append(detail);
            }

            const time = document.createElement("time");
            time.textContent = formatUtc(item.occurredAtUtc);
            time.dateTime = item.occurredAtUtc || "";
            row.append(content, time);
            activityList.append(row);
        }
    }

    async function refresh() {
        setPollState("Обновление…", "warning");
        try {
            const response = await fetch(statusUrl, {
                method: "GET",
                headers: { Accept: "application/json" },
                credentials: "same-origin",
                cache: "no-store"
            });
            if (!response.ok) throw new Error(`Status endpoint returned ${response.status}`);

            const payload = await response.json();
            for (const key of ["web", "database", "analytics"]) {
                updateComponentStatus(key, payload.components?.[key]);
            }
            renderActivities(payload.activities);
            if (updatedAt) updatedAt.textContent = `Обновлено: ${formatUtc(payload.checkedAtUtc)}`;
            setPollState("Обновляется автоматически", "online");
        } catch {
            setPollState("Нет данных мониторинга", "offline");
        } finally {
            window.setTimeout(refresh, pollInterval);
        }
    }

    for (const node of nodes) {
        node.addEventListener("click", () => {
            for (const candidate of nodes) {
                const selected = candidate === node;
                candidate.classList.toggle("is-selected", selected);
                candidate.setAttribute("aria-pressed", String(selected));
            }
            if (detailTitle) detailTitle.textContent = node.dataset.title || "Компонент системы";
            if (detailDescription) detailDescription.textContent = node.dataset.description || "";
        });
    }

    refresh();
})();
