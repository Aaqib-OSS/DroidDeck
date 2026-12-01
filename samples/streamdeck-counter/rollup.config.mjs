// Gera com.droiddeck.counter.sdPlugin/bin (fora do git) com o SDK embutido, como um plugin
// publicado. Para o teste de ponta a ponta, copie esta pasta para fora do repositorio e la:
//   npm install --ignore-scripts && npm run build
//   $env:DROIDDECK_SDPLUGIN = "<copia>\com.droiddeck.counter.sdPlugin"
//   dotnet test tests/DroidDeck.Tests -c Release --filter "FullyQualifiedName~StreamDeckPluginEndToEnd"
import commonjs from "@rollup/plugin-commonjs";
import nodeResolve from "@rollup/plugin-node-resolve";

export default {
	input: "src/plugin.js",
	output: { file: "com.droiddeck.counter.sdPlugin/bin/plugin.js", format: "es" },
	plugins: [
		nodeResolve({ exportConditions: ["node"], preferBuiltins: true }),
		commonjs(),
		{
			name: "module-package-json",
			generateBundle() {
				this.emitFile({ type: "asset", fileName: "package.json", source: `{ "type": "module" }` });
			},
		},
	],
};
