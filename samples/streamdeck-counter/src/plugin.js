// Plugin de teste do host (DroidDeck/Plugins): um contador feito so com a API publica do SDK
// oficial, como um plugin de terceiros faria.
import streamDeck, { SingletonAction } from "@elgato/streamdeck";

const icon = (count) =>
	"data:image/svg+xml;base64," +
	Buffer.from(
		`<svg xmlns="http://www.w3.org/2000/svg" width="72" height="72">` +
			`<text x="36" y="46" font-size="28" text-anchor="middle" fill="#fff">${count}</text></svg>`,
	).toString("base64");

async function render(action, count) {
	await action.setTitle(`${count}`);
	await action.setImage(icon(count));
}

const keyLine = (name, ev) =>
	`${name} ${ev.action.id} multi=${ev.payload.isInMultiAction} desired=${ev.payload.userDesiredState}`;

// So chega se a tela de configuracao desta tecla estiver aberta.
const report = (count) => streamDeck.ui.sendToPropertyInspector({ kind: "status", count });

class Counter extends SingletonAction {
	manifestId = "com.droiddeck.counter.increment";
	known = new Map();

	async onWillAppear(ev) {
		this.known.set(ev.action.id, ev.action);
		// Num passo de multi-acao nao ha coordenadas.
		const where = ev.action.isInMultiAction()
			? "in a multi-action"
			: `at ${ev.action.coordinates.column},${ev.action.coordinates.row}`;
		console.log(`willAppear ${where} on ${ev.action.device.name}`);
		await render(ev.action, ev.payload.settings.count ?? 0);
	}

	async onKeyDown(ev) {
		console.log(keyLine("keyDown", ev));
		const step = ev.payload.settings.step ?? 1;
		await ev.action.setSettings({ ...ev.payload.settings, count: (ev.payload.settings.count ?? 0) + step });
		// Depois de um setSettings o SDK descarta o cache: isto pergunta ao host.
		const { count } = await ev.action.getSettings();
		await render(ev.action, count);
		await ev.action.setState(count % 2);
		await (count % 3 === 0 ? ev.action.showAlert() : ev.action.showOk());
		if (streamDeck.ui.action?.id === ev.action.id) await report(count);
	}

	async onKeyUp(ev) {
		console.log(keyLine("keyUp", ev));
		const global = await streamDeck.settings.getGlobalSettings();
		// As globais tambem sao editadas pela tela de configuracao: nao apagar o resto.
		await streamDeck.settings.setGlobalSettings({ ...global, presses: (global.presses ?? 0) + 1 });
		await streamDeck.system.openUrl("https://example.invalid/counter");
	}

	// Nao pode disparar nas respostas de getSettings(): so quando o Property Inspector muda algo.
	async onDidReceiveSettings(ev) {
		console.log(`didReceiveSettings ${JSON.stringify(ev.payload.settings)}`);
		await render(ev.action, ev.payload.settings.count ?? 0);
	}

	async onSendToPlugin(ev) {
		console.log(`sendToPlugin ${ev.action.id} ${JSON.stringify(ev.payload)}`);
		const settings = await ev.action.getSettings();
		const count = ev.payload.kind === "reset" ? 0 : (settings.count ?? 0);
		if (ev.payload.kind === "reset") {
			await ev.action.setSettings({ ...settings, count });
			await render(ev.action, count);
		}
		await report(count);
	}

	// Salva na despedida: o host precisa guardar mesmo ja tendo tirado a tecla.
	async onWillDisappear(ev) {
		console.log(`willDisappear ${ev.action.id}`);
		await this.known.get(ev.action.id)?.setSettings({ ...ev.payload.settings, farewells: (ev.payload.settings.farewells ?? 0) + 1 });
		this.known.delete(ev.action.id);
	}
}

// Dois estados sem DisableAutomaticStates: quem alterna e o host.
class Switch extends SingletonAction {
	manifestId = "com.droiddeck.counter.switch";

	async onTitleParametersDidChange(ev) {
		const { title, titleParameters, state } = ev.payload;
		console.log(`titleParameters ${title}|${titleParameters.titleAlignment}|${state}`);
	}

	// Recursos: guarda um e pergunta de volta ao DroidDeck.
	async onKeyDown(ev) {
		console.log(keyLine("keyDown", ev));
		const before = await ev.action.getResources();
		await ev.action.setResources({ ...before, [`file${Object.keys(before).length}`]: "C:\\example\\sound.wav" });
		const resources = await ev.action.getResources();
		await ev.action.setTitle(`resources ${Object.keys(resources).length}`);
	}
}

// Um dial do Stream Deck +: girar muda o nivel (de 10 em 10 se apertado), apertar e soltar sem
// girar muda o mudo, tocar na tela troca de layout e o toque longo zera.
class Level extends SingletonAction {
	manifestId = "com.droiddeck.counter.dial";
	turned = new Set();

	async onWillAppear(ev) {
		if (!ev.action.isDial()) return;
		const { column, row } = ev.action.coordinates;
		console.log(`dial willAppear ${ev.payload.controller} at ${column},${row}`);
		await this.show(ev.action, ev.payload.settings);
	}

	// No layout "$B1" a barra se chama "indicator"; no nosso, "level". A chave que o layout
	// atual nao tem e ignorada.
	async show(action, settings) {
		const level = settings.level ?? 50;
		await action.setFeedback({
			value: settings.muted ? "mute" : `${level}%`,
			indicator: { value: level, opacity: settings.muted ? 0.3 : 1 },
			level,
		});
	}

	async change(action, change) {
		await action.setSettings({ ...(await action.getSettings()), ...change });
		await this.show(action, await action.getSettings());
	}

	async onDialRotate(ev) {
		const { ticks, pressed, settings } = ev.payload;
		console.log(`dialRotate ticks=${ticks} pressed=${pressed}`);
		if (pressed) this.turned.add(ev.action.id);
		const level = Math.min(100, Math.max(0, (settings.level ?? 50) + ticks * (pressed ? 10 : 1)));
		await ev.action.setSettings({ ...settings, level });
		await this.show(ev.action, { ...settings, level });
	}

	async onDialDown(ev) {
		console.log(`dialDown ${ev.payload.controller}`);
		this.turned.delete(ev.action.id);
	}

	async onDialUp(ev) {
		console.log(`dialUp ${ev.payload.controller}`);
		if (this.turned.has(ev.action.id)) return;
		await this.change(ev.action, { muted: !ev.payload.settings.muted });
	}

	async onTouchTap(ev) {
		const { tapPos, hold, settings } = ev.payload;
		console.log(`touchTap ${tapPos[0]},${tapPos[1]} hold=${hold}`);
		if (hold) {
			await ev.action.setTitle("Reset");
			await ev.action.setImage("imgs/odd.svg");
			await ev.action.setTriggerDescription({ rotate: "Level from zero", push: "Mute" });
			await this.change(ev.action, { level: 0, muted: false });
			return;
		}
		const custom = !settings.custom;
		await ev.action.setFeedbackLayout(custom ? "layouts/level.json" : "$B1");
		await ev.action.setTriggerDescription();
		await this.change(ev.action, { custom });
	}
}

streamDeck.devices.onDeviceDidConnect(({ device }) => {
	console.log(`deviceDidConnect ${device.name} ${device.size.columns}x${device.size.rows} connected=${device.isConnected}`);
});
streamDeck.devices.onDeviceDidChange(({ device }) => {
	console.log(`deviceDidChange ${device.size.columns}x${device.size.rows}`);
});
streamDeck.system.onSystemDidWakeUp(() => console.log("systemDidWakeUp"));
// Com o programa de teste aberto, abre o perfil que veio com o plugin; ao fechar, volta.
const profile = (name) => streamDeck.profiles.switchToProfile([...streamDeck.devices][0].id, name);
streamDeck.system.onApplicationDidLaunch(async ({ application }) => {
	console.log(`applicationDidLaunch ${application}`);
	await profile("profiles/Sample");
});
streamDeck.system.onApplicationDidTerminate(async ({ application }) => {
	console.log(`applicationDidTerminate ${application}`);
	await profile();
});
streamDeck.ui.onDidAppear(({ action }) => console.log(`propertyInspectorDidAppear ${action.id}`));
streamDeck.ui.onDidDisappear(({ action }) => console.log(`propertyInspectorDidDisappear ${action.id}`));
streamDeck.settings.onDidReceiveGlobalSettings(({ settings }) =>
	console.log(`didReceiveGlobalSettings ${JSON.stringify(settings)}`),
);
streamDeck.actions.registerAction(new Counter());
streamDeck.actions.registerAction(new Switch());
streamDeck.actions.registerAction(new Level());
await streamDeck.connect();
