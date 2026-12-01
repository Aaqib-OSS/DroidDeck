// Property Inspector do exemplo, so com a API de WebSocket do protocolo (sem bibliotecas).
// Nao usa localStorage: no DroidDeck a pagina roda com origem opaca.
(function () {
	"use strict";

	const byId = (id) => document.getElementById(id);
	let socket;
	let uuid;
	let action;
	let settings = {};
	let globalSettings = {};

	// Como as paginas feitas para o Stream Deck: "context" e o uuid da propria pagina.
	function send(event, payload) {
		if (!socket || socket.readyState !== WebSocket.OPEN) return;
		socket.send(JSON.stringify({ event, context: uuid, action, payload }));
	}

	function showSettings() {
		byId("step").value = settings.step ?? 1;
		byId("count").textContent = settings.count ?? 0;
	}

	function showGlobal() {
		byId("note").value = globalSettings.note ?? "";
		byId("presses").textContent = globalSettings.presses ?? 0;
	}

	window.connectElgatoStreamDeckSocket = function (port, inUUID, registerEvent, info, actionInfo) {
		uuid = inUUID;
		const current = JSON.parse(actionInfo);
		action = current.action;
		settings = current.payload.settings;
		showSettings();

		socket = new WebSocket("ws://127.0.0.1:" + port);
		socket.onopen = () => {
			socket.send(JSON.stringify({ event: registerEvent, uuid }));
			byId("connection").textContent = "connected";
			send("getSettings");
			send("getGlobalSettings");
			send("sendToPlugin", { kind: "status" });
		};
		socket.onclose = () => (byId("connection").textContent = "disconnected");
		socket.onmessage = (message) => {
			const data = JSON.parse(message.data);
			if (data.event === "didReceiveSettings") {
				settings = data.payload.settings;
				showSettings();
			} else if (data.event === "didReceiveGlobalSettings") {
				globalSettings = data.payload.settings;
				showGlobal();
			} else if (data.event === "sendToPropertyInspector") {
				byId("reply").textContent = "The plugin says: count " + data.payload.count;
			}
		};
	};

	byId("step").addEventListener("change", () => {
		const step = Math.min(100, Math.max(1, Math.round(Number(byId("step").value)) || 1));
		settings = { ...settings, step };
		send("setSettings", settings);
	});
	byId("note").addEventListener("change", () => {
		globalSettings = { ...globalSettings, note: byId("note").value };
		send("setGlobalSettings", globalSettings);
	});
	byId("ask").addEventListener("click", () => send("sendToPlugin", { kind: "status" }));
	byId("reset").addEventListener("click", () => send("sendToPlugin", { kind: "reset" }));
})();
