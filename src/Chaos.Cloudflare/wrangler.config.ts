import { defineWranglerConfig } from "wrangler/experimental-config";

export default defineWranglerConfig((ctx) => {
	switch (ctx.mode) {
		case "staging": {
			return {
				minify: true,
				build: {
					command: "dotnet build Chaos.Cloudflare.csproj -c Release -m:1 && node patch-shim.mjs",
				},
				assetsDirectory: "public",
			};
		}
		case "production": {
			return {
				minify: true,
				build: {
					command: "dotnet build Chaos.Cloudflare.csproj -c Release -m:1 && node patch-shim.mjs",
				},
				assetsDirectory: "public",
			};
		}
		default: {
			return {
				minify: true,
				build: {
					command: "dotnet build Chaos.Cloudflare.csproj -c Release -m:1 && node patch-shim.mjs",
				},
				assetsDirectory: "public",
			};
		}
	}
});
