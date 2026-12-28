var kleenestar = kleenestar || {};
kleenestar.importatlas = kleenestar.importatlas || {};

/**
 * Shows the imports from Jira and Confluence with their progress and report, and asks for news
 * as long as one of them runs. The endpoint answers every text in the reader's language.
 */
kleenestar.importatlas.JobsCtrl = class extends webexpress.webui.Ctrl {
    /**
     * The pause between two questions, in milliseconds.
     */
    static INTERVAL = 1000;

    /**
     * Initializes the list.
     * @param {HTMLElement} element - The host with the address and the labels.
     */
    constructor(element) {
        super(element);
        this._uri = element.dataset.uri || "";
        this._opened = new Set();
        this._load();
    }

    /**
     * Stops asking.
     */
    destroy() {
        clearTimeout(this._timer);
        this._destroyed = true;
        super.destroy();
    }

    /**
     * Reads the imports, draws them and plans the next question.
     */
    async _load() {
        let jobs = null;

        try {
            const response = await fetch(this._uri, { credentials: "same-origin", headers: { "Accept": "application/json" } });

            jobs = response.ok ? (await response.json()).jobs : null;
        } catch {
            // the server may be starting again; the next question tells
        }

        if (this._destroyed) {
            return;
        }

        if (jobs) {
            this._element.replaceChildren(...(jobs.length ? jobs.map((job) => this._draw(job)) : [this._node("p", "text-secondary", this._label("none"))]));
        }

        if (!jobs || jobs.some((job) => job.active)) {
            this._timer = setTimeout(() => this._load(), this.constructor.INTERVAL * (jobs ? 1 : 5));
        }
    }

    /**
     * Draws an import.
     * @param {object} job - The import as the endpoint describes it.
     * @returns {HTMLElement} The panel.
     */
    _draw(job) {
        const panel = this._node("div", "ks-transfer-job");
        const head = this._node("div", "ks-transfer-job-head");
        const track = this._node("div", "progress");
        const bar = this._node("div", "progress-bar");

        head.append(
            this._node("span", "ks-transfer-job-phase", `${job.title} – ${job.phase}`),
            this._node("span", "ks-transfer-job-percent", `${job.progress} %`)
        );

        track.setAttribute("role", "progressbar");
        track.setAttribute("aria-valuemin", "0");
        track.setAttribute("aria-valuemax", "100");
        track.setAttribute("aria-valuenow", String(job.progress));
        bar.style.width = `${job.progress}%`;
        bar.classList.toggle("progress-bar-striped", job.active);
        bar.classList.toggle("progress-bar-animated", job.active);
        bar.classList.toggle("bg-success", job.state === "finished");
        bar.classList.toggle("bg-danger", job.state === "failed");
        track.append(bar);
        panel.append(head, track);

        if (job.problem) {
            const error = this._node("div", "ks-transfer-job-error", job.problem);

            error.setAttribute("role", "alert");
            panel.append(error);
        }

        if (job.counts.length) {
            panel.append(this._node("div", "ks-transfer-job-ready-meta", job.counts.map((count) => `${count.label}: ${count.value}`).join(" · ")));
        }

        if (job.notes.length) {
            panel.append(this._notes(job));
        }

        const actions = this._node("div", "ks-transfer-job-ready");

        if (job.workspace?.uri) {
            const link = this._node("a", "btn btn-sm btn-outline-primary", `${this._label("open")}: ${job.workspace.name}`);

            link.href = job.workspace.uri;
            actions.append(link);
        }

        if (job.active) {
            const cancel = this._node("button", "btn btn-sm btn-outline-danger", this._label("cancel"));

            cancel.type = "button";
            cancel.addEventListener("click", () => this._cancel(job.id, cancel));
            actions.append(cancel);
        }

        if (actions.childElementCount) {
            panel.append(actions);
        }

        return panel;
    }

    /**
     * Draws the notes of an import, folded until the reader opens them.
     * @param {object} job - The import.
     * @returns {HTMLElement} The notes.
     */
    _notes(job) {
        const details = this._node("details", "ks-transfer-job-ready-meta");
        const list = this._node("ul", "mb-0");

        details.open = this._opened.has(job.id);
        details.addEventListener("toggle", () => details.open ? this._opened.add(job.id) : this._opened.delete(job.id));
        list.append(...job.notes.map((note) => this._node("li", "", note)));
        details.append(this._node("summary", "", `${this._label("notes")} (${job.notes.length})`), list);

        return details;
    }

    /**
     * Stops an import.
     * @param {string} id - The id of the import.
     * @param {HTMLButtonElement} button - The button that was pressed.
     */
    async _cancel(id, button) {
        button.disabled = true;

        try {
            await fetch(`${this._uri}?id=${encodeURIComponent(id)}`, { method: "DELETE", credentials: "same-origin" });
        } catch {
            button.disabled = false;
        }
    }

    /**
     * Returns a label the page brought along.
     * @param {string} name - The name of the label.
     * @returns {string} The text.
     */
    _label(name) {
        return this._element.getAttribute(`data-label-${name}`) || "";
    }

    /**
     * Creates an element.
     * @param {string} tag - The tag.
     * @param {string} className - The classes.
     * @param {string} [text] - The text.
     * @returns {HTMLElement} The element.
     */
    _node(tag, className, text) {
        const node = document.createElement(tag);

        node.className = className;

        if (text !== undefined) {
            node.textContent = text;
        }

        return node;
    }
};

webexpress.webui.Controller.registerClass("wx-kleenestar-atlas-jobs", kleenestar.importatlas.JobsCtrl);
