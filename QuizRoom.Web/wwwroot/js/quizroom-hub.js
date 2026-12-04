(() => {
    const connections = new Map();
    const SESSION_KEY = "quizroom.player";

    const playerHandlers = {
        PlayerJoined: "OnPlayerJoined",
        PlayerLeft: "OnPlayerLeft",
        GameStarted: "OnGameStarted",
        QuestionStarted: "OnQuestionStarted",
        PlayerQuestionEnded: "OnPlayerQuestionEnded",
        PlayerFinished: "OnPlayerFinished",
        GameEnded: "OnGameEnded",
        HostDisconnected: "OnHostDisconnected"
    };

    function callbacks(connection, dotnet, names) {
        for (const [eventName, methodName] of Object.entries(names)) {
            connection.on(eventName, (...args) => dotnet.invokeMethodAsync(methodName, ...args));
        }
    }

    /// Создаёт соединение с хабом. watch = true (экран игрока): сообщаем странице об обрыве и восстановлении связи.
    async function createConnection(id, dotnet, handlers, watch) {
        if (!window.signalR) throw new Error("Клиент SignalR не загружен");
        const connection = new signalR.HubConnectionBuilder()
            .withUrl("/hubs/game")
            .withAutomaticReconnect([0, 1000, 2000, 5000, 10000])
            .build();
        callbacks(connection, dotnet, handlers);
        if (watch) {
            connection.onreconnecting(() => dotnet.invokeMethodAsync("OnConnectionState", "reconnecting"));
            connection.onreconnected(() => dotnet.invokeMethodAsync("OnReconnected"));
            connection.onclose(() => dotnet.invokeMethodAsync("OnConnectionState", "closed"));
        }
        await connection.start();
        connections.set(id, connection);
        return connection;
    }

    /// RejoinRoom; если игрока нет (отключился в лобби и был удалён), входим как новый игрок.
    async function rejoinOnConnection(c, code, nick) {
        const r = await c.invoke("RejoinRoom", code, nick);
        if (r.success || r.error !== "Игрок не найден") return r;
        const j = await c.invoke("JoinRoom", code, nick);
        if (!j.success) return { success: false, error: j.error, status: 0, totalPlayers: 0, currentQuestion: null, alreadyAnswered: false, lastResult: null };
        return { success: true, error: null, status: 0, totalPlayers: 0, currentQuestion: null, alreadyAnswered: false, lastResult: null };
    }

    /// Сообщает ведущему, когда игрок уходит с вкладки/сворачивает браузер и когда возвращается.
    const activityHandlers = new Map();
    function watchActivity(id, c, code) {
        unwatchActivity(id);
        const handler = () => {
            if (c.state !== signalR.HubConnectionState.Connected) return;
            c.invoke("ReportActivity", code, document.hidden).catch(() => { });
        };
        document.addEventListener("visibilitychange", handler);
        activityHandlers.set(id, handler);
    }
    function unwatchActivity(id) {
        const h = activityHandlers.get(id);
        if (h) { document.removeEventListener("visibilitychange", h); activityHandlers.delete(id); }
    }

    window.quizRoom = {
        async auth(endpoint, login, password) {
            const response = await fetch(endpoint, {
                method: "POST",
                credentials: "same-origin",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ login, password })
            });
            return await response.json();
        },
        async logout() {
            await fetch("/api/auth/logout", { method: "POST", credentials: "same-origin" });
        },
        async startHost(id, quizId, dotnet) {
            try {
                const c = await createConnection(id, dotnet, {
                    PlayerJoined: "OnPlayerJoined",
                    PlayerLeft: "OnPlayerLeft",
                    ProgressChanged: "OnProgressChanged",
                    GameEnded: "OnGameEnded",
                    HostDisconnected: "OnHostDisconnected",
                    PlayerActivity: "OnPlayerActivity"
                }, false);
                const result = await c.invoke("CreateRoom", quizId);
                if (!result.success) {
                    await c.stop();
                    connections.delete(id);
                    return "ERROR:" + (result.error || "Не удалось создать комнату");
                }
                return result.roomCode;
            } catch (e) {
                return "ERROR:" + (e?.message || String(e));
            }
        },
        async hostAction(id, method, code) {
            const c = connections.get(id);
            if (!c) throw new Error("Нет подключения к игровой комнате");
            return await c.invoke(method, code);
        },
        /// Вызов произвольного метода хаба ведущего с любым числом аргументов (настройки комнаты и т.п.).
        async hostInvoke(id, method, ...args) {
            const c = connections.get(id);
            if (!c) throw new Error("Нет подключения к игровой комнате");
            return await c.invoke(method, ...args);
        },
        async connectPlayer(id, code, nick, dotnet) {
            try {
                const c = await createConnection(id, dotnet, playerHandlers, true);
                const result = await c.invoke("JoinRoom", code, nick);
                if (!result.success) {
                    await c.stop();
                    connections.delete(id);
                    return "ERROR:" + (result.error || "Не удалось войти");
                }
                watchActivity(id, c, code);
                return "OK";
            } catch (e) {
                return "ERROR:" + (e?.message || String(e));
            }
        },
        /// Новое соединение + возврат в комнату (после перезагрузки страницы или полной потери связи).
        async resumePlayer(id, code, nick, dotnet) {
            try {
                const old = connections.get(id);
                if (old) { connections.delete(id); try { await old.stop(); } catch { } }
                const c = await createConnection(id, dotnet, playerHandlers, true);
                const r = await rejoinOnConnection(c, code, nick);
                if (!r.success) { await c.stop(); connections.delete(id); }
                else watchActivity(id, c, code);
                return r;
            } catch (e) {
                return { success: false, error: e?.message || String(e), status: 0, totalPlayers: 0, currentQuestion: null, alreadyAnswered: false, lastResult: null };
            }
        },
        /// Возврат на уже восстановленном автоматически соединении (новый connectionId на сервере).
        async rejoinPlayer(id, code, nick) {
            const c = connections.get(id);
            if (!c) throw new Error("Нет подключения");
            return await rejoinOnConnection(c, code, nick);
        },
        async submitAnswer(id, code, optionId) {
            const c = connections.get(id);
            if (!c) throw new Error("Нет подключения");
            return await c.invoke("SubmitAnswer", code, optionId);
        },
        saveSession(code, nick) {
            try { sessionStorage.setItem(SESSION_KEY, JSON.stringify({ code, nick })); } catch { }
        },
        loadSession() {
            try { return sessionStorage.getItem(SESSION_KEY); } catch { return null; }
        },
        profileGet() {
            try { return localStorage.getItem("quizroom.profile") || ""; } catch { return ""; }
        },
        profileSet(json) {
            try { localStorage.setItem("quizroom.profile", json); } catch { }
        },
        getTheme() { return currentTheme(); },
        setTheme(name) { applyTheme(name); },
        historyGet() {
            try { return localStorage.getItem("quizroom.history") || "[]"; } catch { return "[]"; }
        },
        historyAdd(json) {
            try {
                const list = JSON.parse(localStorage.getItem("quizroom.history") || "[]");
                list.unshift(JSON.parse(json));
                localStorage.setItem("quizroom.history", JSON.stringify(list.slice(0, 30)));
            } catch { }
        },
        clearSession() {
            try { sessionStorage.removeItem(SESSION_KEY); } catch { }
        },
        async stop(id) {
            unwatchActivity(id);
            const c = connections.get(id);
            if (c) {
                connections.delete(id);
                await c.stop();
            }
        }
    };

    // ---------------- Темы оформления (переключатель слева внизу, снег для новогодней) ----------------
    const THEMES = [
        { id: "default", title: "Фиолетовая", color: "#6d28d9" },
        { id: "newyear", title: "Новогодняя", color: "#c81e3a" }
    ];

    function currentTheme() {
        try { return localStorage.getItem("quizroom.theme") || "default"; } catch { return "default"; }
    }

    function renderSnow(on) {
        let box = document.getElementById("qr-snow");
        if (!on) { box?.remove(); return; }
        if (box) return;
        box = document.createElement("div");
        box.id = "qr-snow";
        for (let i = 0; i < 60; i++) {
            const f = document.createElement("i");
            const size = 3 + Math.random() * 6;
            f.style.cssText = `left:${Math.random() * 100}%;width:${size}px;height:${size}px;` +
                `animation-duration:${6 + Math.random() * 10}s;animation-delay:${-Math.random() * 12}s;opacity:${0.4 + Math.random() * 0.5}`;
            box.appendChild(f);
        }
        document.body.appendChild(box);
    }

    function applyTheme(name) {
        if (!THEMES.some(t => t.id === name)) name = "default";
        document.documentElement.dataset.theme = name;
        try { localStorage.setItem("quizroom.theme", name); } catch { }
        renderSnow(name === "newyear");
        document.querySelectorAll("#qr-theme .qr-theme-menu button").forEach(b => b.classList.toggle("on", b.dataset.id === name));
    }

    function mountThemeSwitcher() {
        if (document.getElementById("qr-theme") || !document.body) return;
        const box = document.createElement("div");
        box.id = "qr-theme";
        box.innerHTML = '<button class="qr-theme-toggle" type="button" title="Тема оформления" aria-label="Тема оформления">🎨</button>' +
            '<div class="qr-theme-menu">' +
            THEMES.map(t => `<button type="button" data-id="${t.id}"><span class="qr-sw" style="background:${t.color}"></span>${t.title}</button>`).join("") +
            '</div>';
        box.querySelector(".qr-theme-toggle").addEventListener("click", () => box.classList.toggle("open"));
        box.querySelectorAll(".qr-theme-menu button").forEach(b => b.addEventListener("click", () => {
            applyTheme(b.dataset.id);
            box.classList.remove("open");
        }));
        document.body.appendChild(box);
        applyTheme(currentTheme());
    }

    mountThemeSwitcher();
    // Blazor может перерисовать body: возвращаем переключатель, если его убрали
    new MutationObserver(() => { if (!document.getElementById("qr-theme")) mountThemeSwitcher(); })
        .observe(document.body, { childList: true });
})();
