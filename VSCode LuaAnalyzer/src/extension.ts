"use strict";
import * as v from "vscode";
import colors from "./colors";
import annotations from "./annotations";
import editing from "./editing";
import { optional } from "./settings";
import monitor from "./monitor";
import updates from "./updates";
import symbols from "./symbols";
import structure from "./structure";
import { assistance, capabilities, type ServerInfo } from "./assistance";
import diagnostics from "./diagnostics";
type Pos = { line: number; character: number };
type Span = { start: Pos; end: Pos };
type Hit = {
	uri: string;
	targetUri?: string;
	range: Span;
	targetSelectionRange?: Span;
	targetRange?: Span;
};
type Content = string | { kind: string; value: string };
const { performance } = require("node:perf_hooks");
import Client, { analyzerPath } from "./client";
let client: Client;
export const deactivate = () => client?.close();
export const activate = async (ctx: v.ExtensionContext) => {
	const { workspace: w, window: win, commands: cmd, languages: lang } = v;
	const out = win.createOutputChannel("LuaAnalyzer", { log: true });
	const status = win.createStatusBarItem(v.StatusBarAlignment.Left, 20);
	const use = (...items: v.Disposable[]) => ctx.subscriptions.push(...items);
	use(
		out,
		status,
		cmd.registerCommand("luaProbe.log", () => out.show(true)),
	);
	const log = (s: string) => out.error(s);
	const trace =
		ctx.extensionMode === v.ExtensionMode.Development ||
		w.getConfiguration("luaAnalyzer").get<boolean>("debugLogging", false)
			? (s: string) => out.info(s)
			: undefined;
	const stats = monitor(trace);
	use(
		stats,
		updates(ctx, log, trace),
		cmd.registerCommand("luaProbe.settings", () =>
			cmd.executeCommand(
				"workbench.action.openSettings",
				"@ext:" + ctx.extension.id,
			),
		),
	);
	const supported = (d?: v.TextDocument) =>
		d?.uri.scheme === "file" &&
		(d.languageId === "lua" || /\.(lua|proto)$/i.test(d.fileName));
	const roots = () =>
		(w.workspaceFolders || [])
			.filter((x) => x.uri.scheme === "file")
			.map((x) => ({ uri: x.uri.toString(), name: x.name }));
	let ready = false,
		starting = false;
	status.command = "luaProbe.log";
	const show = () => {
		if (supported(win.activeTextEditor?.document)) {
			status.show();
		} else {
			status.hide();
		}
	};
	const blocked = () =>
		["tangzx.emmylua", "local-luaanalyzer.lua-analyzer-colors"].filter((id) =>
			v.extensions.getExtension(id),
		);
	const fail = (e: unknown) => {
		ready = false;
		status.text = "LuaAnalyzer: 离线";
		log(String(e));
		cmd.executeCommand("setContext", "luaProbe.ready", false);
	};
	const ids = new Map();
	let next = 0,
		run = 0;
	const key = (uri: v.Uri): number => {
		const s = uri.fsPath.toLowerCase();
		if (!ids.has(s)) {
			ids.set(s, ++next);
		}
		return ids.get(s);
	};
	function open(d: v.TextDocument) {
		if (!supported(d)) {
			return;
		}
		trace?.(`open doc=${key(d.uri)} lines=${d.lineCount}`);
		if (ready) {
			client.notify("textDocument/didOpen", {
				textDocument: {
					uri: d.uri.toString(),
					languageId: d.languageId,
					version: d.version,
					text: d.getText(),
				},
			});
		} else if (!starting) {
			start();
		}
	}
	const pos = (p: Pos) => ({ line: p.line, character: p.character });
	const range = (r: Span) =>
		new v.Range(r.start.line, r.start.character, r.end.line, r.end.character);
	const args = (d: v.TextDocument, p: Pos) => ({
		textDocument: { uri: d.uri.toString() },
		position: pos(p),
	});
	async function lookup(
		d: v.TextDocument,
		p: Pos,
		token: v.CancellationToken | null,
		tag: string,
	) {
		const version = d.version;
		const result = await client.call<Hit | Hit[]>(
			"textDocument/definition",
			args(d, p),
			token,
			tag,
		);
		if (token?.isCancellationRequested || version !== d.version) {
			return [];
		}
		const hits = (Array.isArray(result) ? result : result ? [result] : []).map(
			(l) =>
				new v.Location(
					v.Uri.parse(l.targetUri || l.uri),
					range(l.targetSelectionRange || l.range || l.targetRange),
				),
		);
		trace?.(
			`${tag} providerReturn count=${hits.length} target=${hits.length ? key(hits[0].uri) : "-"}`,
		);
		return hits;
	}
	use(
		cmd.registerCommand("luaProbe.direct", async () => {
			const ed = win.activeTextEditor;
			if (!ready || !ed || !supported(ed.document)) {
				win.showWarningMessage(status.text);
				return;
			}
			const tag = `direct:${++run} doc=${key(ed.document.uri)}`,
				t = performance.now();
			const mark = (s: string) =>
				trace?.(`${tag} ${s} ${(performance.now() - t).toFixed(1)}ms`);
			mark("start");
			const hits = await lookup(ed.document, ed.selection.active, null, tag);
			if (win.activeTextEditor !== ed) {
				return;
			}
			if (!hits.length) {
				mark("no target");
				return;
			}
			const hit =
				hits.length === 1
					? hits[0]
					: (
							await win.showQuickPick(
								hits.map((h) => ({
									label:
										w.asRelativePath(h.uri) + ":" + (h.range.start.line + 1),
									h,
								})),
							)
						)?.h;
			if (!hit || hit.uri.scheme !== "file") {
				return;
			}
			mark("beforeOpen");
			const doc = await w.openTextDocument(hit.uri);
			mark("afterOpen");
			await win.showTextDocument(doc, { selection: hit.range, preview: true });
			mark("afterShow");
		}),
	);
	async function start() {
		if (starting) {
			return;
		}
		starting = true;
		const conflicts = blocked();
		if (conflicts.length) {
			status.text = "LuaAnalyzer: 未隔离";
			status.tooltip = "请在此工作区禁用 " + conflicts.join(", ");
			log(status.tooltip);
			show();
			return;
		}
		status.text = "LuaAnalyzer: 加载中";
		show();
		try {
			const custom =
				w.getConfiguration("luaAnalyzer").inspect<string>("analyzerPath")
					?.globalValue ?? "";
			let exe: string;
			try {
				exe = analyzerPath(ctx.extensionPath, custom);
			} catch (error) {
				void win.showErrorMessage(String(error), "打开设置").then((choice) => {
					if (choice) {
						void cmd.executeCommand(
							"workbench.action.openSettings",
							"luaAnalyzer.analyzerPath",
						);
					}
				});
				throw error;
			}
			trace?.(`Analyzer: ${exe}`);
			client = new Client(exe, log, fail, trace);
			stats.attach(client);
			const folders = roots();
			const info = await client.call<ServerInfo>("initialize", {
				processId: process.pid,
				clientInfo: { name: "Visual Studio Code" },
				rootUri: folders[0]?.uri || null,
				workspaceFolders: folders,
				capabilities: {
					experimental: { luaAnalyzerStructure: true },
					workspace: { workspaceFolders: true, symbol: {} },
					textDocument: {
						...capabilities,
						inlayHint: {
							resolveSupport: { properties: ["tooltip", "label.location"] },
						},
						codeLens: {},
						formatting: {},
						rangeFormatting: {},
						onTypeFormatting: {},
						codeAction: {
							codeActionLiteralSupport: {
								codeActionKind: { valueSet: ["quickfix"] },
							},
						},
						documentSymbol: { hierarchicalDocumentSymbolSupport: true },
						foldingRange: { lineFoldingOnly: true },
						references: {},
						documentHighlight: {},
						rename: { prepareSupport: true },
						hover: { contentFormat: ["markdown", "plaintext"] },
						definition: { linkSupport: false },
					},
				},
			});
			if (!info) {
				throw Error("LuaAnalyzer initialization failed");
			}
			client.notify("initialized", {});
			use(optional("assistance", () => assistance(client, info, log)));
			use(diagnostics(client, log));
			ready = true;
			for (const d of w.textDocuments) {
				if (supported(d)) {
					open(d);
				}
			}
			const selector: v.DocumentSelector = [
				{ scheme: "file", language: "lua" },
				{ scheme: "file", pattern: "**/*.[lL][uU][aA]" },
				{ scheme: "file", pattern: "**/*.[pP][rR][oO][tT][oO]" },
			];
			use(
				...symbols(client, selector),
				...structure(client, selector),
				...annotations(client, ctx.workspaceState),
				optional("editing", () => editing(client)),
				lang.registerDefinitionProvider(selector, {
					provideDefinition: (d, p, token) =>
						lookup(
							d,
							p,
							token,
							trace ? `standard:${++run} doc=${key(d.uri)}` : "",
						),
				}),
				lang.registerHoverProvider(selector, {
					async provideHover(d, p, token) {
						const h = await client.call<{
							contents: Content | Content[];
							range?: Span;
						}>(
							"textDocument/hover",
							args(d, p),
							token,
							trace ? `hover:${++run} doc=${key(d.uri)}` : "",
						);
						if (!h || token.isCancellationRequested) {
							return;
						}
						const content = ([] as Content[])
							.concat(h.contents)
							.map((c) =>
								typeof c === "string"
									? new v.MarkdownString(c)
									: c.kind === "plaintext"
										? new v.MarkdownString().appendText(c.value)
										: new v.MarkdownString(c.value),
							);
						return new v.Hover(content, h.range ? range(h.range) : undefined);
					},
				}),
			);
			use(colors(v, client, supported, key, log, ctx.workspaceState));
			await cmd.executeCommand("setContext", "luaProbe.ready", true);
			status.text = "LuaAnalyzer: 就绪";
			status.tooltip = "F12 标准跳转 / Ctrl+Alt+F12 直接跳转，点击查看计时";
			show();
			trace?.("ready pid=" + client.proc.pid);
		} catch (e) {
			fail(e);
			await client?.close();
		}
	}
	use(
		w.onDidOpenTextDocument(open),
		w.onDidCloseTextDocument((d) => {
			if (ready && supported(d)) {
				trace?.(`close doc=${key(d.uri)}`);
				client.notify("textDocument/didClose", {
					textDocument: { uri: d.uri.toString() },
				});
			}
		}),
		w.onDidChangeTextDocument((e) => {
			const d = e.document;
			if (ready && supported(d) && e.contentChanges.length) {
				client.notify("textDocument/didChange", {
					textDocument: { uri: d.uri.toString(), version: d.version },
					contentChanges: [{ text: d.getText() }],
				});
			}
		}),
		w.onDidSaveTextDocument((d) => {
			if (ready && supported(d)) {
				client.notify("textDocument/didSave", {
					textDocument: { uri: d.uri.toString() },
				});
			}
		}),
		w.onDidChangeWorkspaceFolders((e) => {
			if (ready) {
				const map = (xs: readonly v.WorkspaceFolder[]) =>
					xs.map((x) => ({ uri: x.uri.toString(), name: x.name }));
				client.notify("workspace/didChangeWorkspaceFolders", {
					event: { added: map(e.added), removed: map(e.removed) },
				});
			}
		}),
		win.onDidChangeActiveTextEditor((e) => {
			show();
			if (e && supported(e.document)) {
				trace?.(`active doc=${key(e.document.uri)}`);
			}
		}),
		win.onDidChangeVisibleTextEditors((es) => {
			for (const e of es) {
				if (supported(e.document)) {
					trace?.(`visible doc=${key(e.document.uri)}`);
				}
			}
		}),
	);
	let tick = performance.now();
	const timer = setInterval(() => {
		const now = performance.now();
		stats.tick(now - tick - 100);
		if (now - tick > 300) {
			trace?.(`hostTimerLag ${(now - tick - 100).toFixed(1)}ms`);
		}
		tick = now;
	}, 100);
	use({
		dispose() {
			clearInterval(timer);
		},
	});
	if (roots().length || w.textDocuments.some(supported)) {
		await start();
	}
};
