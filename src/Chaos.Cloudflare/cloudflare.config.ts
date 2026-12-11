import { bindings, defineConfig, exports, triggers } from "cf/config";

// Modes replace wrangler environments: `cf deploy --mode staging` (no mode is the local-development configuration).
// The Durable Objects stay bound by name in `env` (not through `exports.X`): the C# code finds them with `env.GetDurableObject("PUSH")`.
// D1 migrations are not part of this file: `cf d1 migrations apply <database id>` reads ./migrations (see README.md).
// Secrets are uploaded with `--secrets-file` or `cf workers secrets update`; local development reads .dev.vars.

export default defineConfig((ctx) => {
	switch (ctx.mode) {
		case "staging": {
			return {
				worker: {
					name: "chaos-staging",
					compatibilityDate: "2026-01-01",
					entrypoint: "build/worker/shim.mjs",
					observability: {
						enabled: true,
						headSamplingRate: 1,
					},
					assets: {
						runWorkerFirst: [
							"/v1/*",
							"/v2/*",
							"/signin*",
							"/connect/*",
							"/mcp*",
							"/invite/*",
							"/share/*",
							"/.well-known/*",
							"/health/*",
						],
					},
					triggers: [
						triggers.scheduled({
							schedule: "* * * * *",
						}),
						triggers.scheduled({
							schedule: "*/15 * * * *",
						}),
					],
					env: {
						CHAOS_ENV: bindings.text("staging"),
						CHAOS_BLOB_SCAN: bindings.text("none"),
						CHAOS_MAIL_ACCOUNT_ID: bindings.text("b420f3cbff7eee378509babfaf52cb19"),
						CHAOS_MAIL_FROM: bindings.text("noreply@chaos.dabd.xyz"),
						CHAOS_COOKIE_KEY: bindings.secret(),
						CHAOS_BLOB_MASTER_KEY: bindings.secret(),
						CHAOS_EMAIL_API_TOKEN: bindings.secret(),
						DB: bindings.d1({
							name: "chaos-staging",
							id: "d5b9c5a3-c5bc-44dc-b19a-2859a39db1b7",
						}),
						BLOBS: bindings.r2({
							name: "chaos-blobs-staging",
						}),
						// Feed articles, so opening the Feeds page does not ask the publishers again (Web/FeedArticleCache.cs).
						FEEDS: bindings.kv({
							id: "1f7425279c184b0e90c9e7de33350918",
						}),
						PUSH: bindings.durableObject({
							worker: "chaos-staging",
							exportName: "PushDO",
						}),
						HUB: bindings.durableObject({
							worker: "chaos-staging",
							exportName: "AccountHubDO",
						}),
						PRESENCE: bindings.durableObject({
							worker: "chaos-staging",
							exportName: "PresenceDO",
						}),
					},
					exports: {
						PushDO: exports.durableObject({
							storage: "sqlite",
						}),
						AccountHubDO: exports.durableObject({
							storage: "sqlite",
						}),
						PresenceDO: exports.durableObject({
							storage: "sqlite",
						}),
					},
				},
			};
		}
		case "production": {
			return {
				worker: {
					name: "chaos-production",
					compatibilityDate: "2026-01-01",
					entrypoint: "build/worker/shim.mjs",
					observability: {
						enabled: true,
						headSamplingRate: 1,
					},
					assets: {
						runWorkerFirst: [
							"/v1/*",
							"/v2/*",
							"/signin*",
							"/connect/*",
							"/mcp*",
							"/invite/*",
							"/share/*",
							"/.well-known/*",
							"/health/*",
						],
					},
					triggers: [
						triggers.scheduled({
							schedule: "* * * * *",
						}),
						triggers.scheduled({
							schedule: "*/15 * * * *",
						}),
					],
					env: {
						CHAOS_ENV: bindings.text("production"),
						CHAOS_MAIL_ACCOUNT_ID: bindings.text("b420f3cbff7eee378509babfaf52cb19"),
						CHAOS_MAIL_FROM: bindings.text("noreply@chaos.dabd.xyz"),
						CHAOS_COOKIE_KEY: bindings.secret(),
						CHAOS_BLOB_MASTER_KEY: bindings.secret(),
						CHAOS_EMAIL_API_TOKEN: bindings.secret(),
						DB: bindings.d1({
							name: "chaos-production",
							id: "REPLACE-after-wrangler-d1-create-chaos-production",
						}),
						BLOBS: bindings.r2({
							name: "chaos-blobs-production",
						}),
						// Feed articles, so opening the Feeds page does not ask the publishers again (Web/FeedArticleCache.cs).
						FEEDS: bindings.kv({
							id: "REPLACE-after-cf-kv-namespace-create-chaos-feeds-production",
						}),
						PUSH: bindings.durableObject({
							worker: "chaos-production",
							exportName: "PushDO",
						}),
						HUB: bindings.durableObject({
							worker: "chaos-production",
							exportName: "AccountHubDO",
						}),
						PRESENCE: bindings.durableObject({
							worker: "chaos-production",
							exportName: "PresenceDO",
						}),
					},
					exports: {
						PushDO: exports.durableObject({
							storage: "sqlite",
						}),
						AccountHubDO: exports.durableObject({
							storage: "sqlite",
						}),
						PresenceDO: exports.durableObject({
							storage: "sqlite",
						}),
					},
				},
			};
		}
		default: {
			return {
				worker: {
					name: "chaos",
					compatibilityDate: "2026-01-01",
					entrypoint: "build/worker/shim.mjs",
					observability: {
						enabled: false,
					},
					assets: {
						runWorkerFirst: [
							"/v1/*",
							"/v2/*",
							"/signin*",
							"/connect/*",
							"/mcp*",
							"/invite/*",
							"/share/*",
							"/.well-known/*",
							"/health/*",
						],
					},
					triggers: [
						triggers.scheduled({
							schedule: "* * * * *",
						}),
						triggers.scheduled({
							schedule: "*/15 * * * *",
						}),
					],
					env: {
						CHAOS_COOKIE_KEY: bindings.secret(),
						CHAOS_BLOB_MASTER_KEY: bindings.secret(),
						// Read from .dev.vars: `cf dev` passes on only the bindings declared here.
						CHAOS_DEV_OUTBOX: bindings.secret(),
						CHAOS_BLOB_SCAN: bindings.secret(),
						CHAOS_SIGNIN_IP_PER_HOUR: bindings.secret(),
						CHAOS_INVITE_IP_PER_HOUR: bindings.secret(),
						CHAOS_INVITE_ACCOUNT_PER_HOUR: bindings.secret(),
						DB: bindings.d1({
							name: "chaos",
							id: "00000000-0000-4000-8000-000000000001",
						}),
						BLOBS: bindings.r2({
							name: "chaos-blobs",
						}),
						// Feed articles, so opening the Feeds page does not ask the publishers again (Web/FeedArticleCache.cs).
						FEEDS: bindings.kv({
							id: "00000000000040008000000000000002",
						}),
						PUSH: bindings.durableObject({
							worker: "chaos",
							exportName: "PushDO",
						}),
						HUB: bindings.durableObject({
							worker: "chaos",
							exportName: "AccountHubDO",
						}),
						PRESENCE: bindings.durableObject({
							worker: "chaos",
							exportName: "PresenceDO",
						}),
					},
					exports: {
						PushDO: exports.durableObject({
							storage: "sqlite",
						}),
						AccountHubDO: exports.durableObject({
							storage: "sqlite",
						}),
						PresenceDO: exports.durableObject({
							storage: "sqlite",
						}),
					},
				},
			};
		}
	}
});
