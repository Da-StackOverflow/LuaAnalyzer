"use strict";
import type * as V from "vscode";
import type Client from "./client";
import { switches } from "./settings";
export default (
	v: typeof V,
	client: Client,
	supported: (d: V.TextDocument) => boolean,
	key: (u: V.Uri) => number,
	log: (s: string) => void,
	state: V.Memento,
) => {
	const win = v.window,
		ws = v.workspace,
		pages = new WeakMap<
			V.TextDocument,
			{ version: number; data: Map<number, number[]> }
		>();
	const size = 96,
		styles = new Map<string, V.TextEditorDecorationType>();
	const setting = "luaAnalyzer.fixedColors";
	const pref = switches(state);
	let enabled = pref.read("fixedColors", setting),
		disposed = false,
		timer: NodeJS.Timeout | null,
		pending: V.CancellationTokenSource | null,
		legend: string[],
		revision = 0;
	let painted = new WeakMap<V.TextEditor, number[][]>();
	function schedule(delay = 35) {
		revision++;
		clearTimeout(timer ?? undefined);
		if (enabled && !disposed && legend) {
			timer = setTimeout(() => {
				timer = null;
				run();
			}, delay);
		}
	}
	function interrupt(delay: number) {
		pending?.cancel();
		schedule(delay);
	}
	function draw(editor: V.TextEditor, blocks: number[][]) {
		const old = painted.get(editor) || [];
		if (old.length === blocks.length && old.every((b, i) => b === blocks[i])) {
			return;
		}
		const groups = new Map<V.TextEditorDecorationType, V.Range[]>();
		for (const rows of blocks) {
			for (let i = 0; i < rows.length; i += 4) {
				const style = styles.get(legend[rows[i + 3]]);
				if (!style) {
					continue;
				}
				if (!groups.has(style)) {
					groups.set(style, []);
				}
				const line = rows[i],
					col = rows[i + 1];
				groups
					.get(style)!
					.push(new v.Range(line, col, line, col + rows[i + 2]));
			}
		}
		for (const style of styles.values()) {
			if (groups.has(style) || old.length) {
				editor.setDecorations(style, groups.get(style) || []);
			}
		}
		painted.set(editor, blocks);
	}
	async function run() {
		if (pending || !enabled || disposed) {
			return;
		}
		const epoch = revision;
		try {
			for (const editor of win.visibleTextEditors) {
				const d = editor.document;
				if (!supported(d) || !editor.visibleRanges.length) {
					continue;
				}
				const version = d.version,
					wanted = new Set<number>(),
					blocks: number[][] = [];
				for (const r of editor.visibleRanges) {
					const last = Math.min(d.lineCount - 1, r.end.line + 12);
					for (
						let n = Math.floor(Math.max(0, r.start.line - 12) / size);
						n <= Math.floor(last / size);
						n++
					) {
						wanted.add(n);
					}
				}
				let cache = pages.get(d);
				if (cache?.version !== version) {
					pages.set(d, (cache = { version, data: new Map() }));
				}
				for (const n of wanted) {
					let rows = cache.data.get(n);
					if (!rows) {
						const source = (pending = new v.CancellationTokenSource());
						const start = n * size;
						let result;
						try {
							result = await client.call<{ version: number; rows: number[] }>(
								"luaAnalyzer/colorRows",
								{
									uri: d.uri.toString(),
									version,
									start,
									end: Math.min(start + size, d.lineCount),
								},
								source.token,
								client.trace ? `color doc=${key(d.uri)} row=${start}` : "",
							);
						} finally {
							pending = null;
							source.dispose();
						}
						if (disposed || !enabled || d.isClosed || version !== d.version) {
							return;
						}
						if (result?.version !== version) {
							if (epoch !== revision) {
								return;
							}
							break;
						}
						rows = result.rows;
					}
					cache.data.delete(n);
					cache.data.set(n, rows);
					if (cache.data.size > 32) {
						cache.data.delete(cache.data.keys().next().value!);
					}
					if (epoch !== revision) {
						return;
					}
					blocks.push(rows);
				}
				if (
					blocks.length === wanted.size &&
					win.visibleTextEditors.includes(editor)
				) {
					draw(editor, blocks);
				}
			}
		} catch (err) {
			if (!disposed) {
				log(`color error: ${String(err)}`);
			}
		} finally {
			if (epoch !== revision && !disposed && enabled && !pending && !timer) {
				schedule();
			}
		}
	}
	client.onNavigation = () => interrupt(90);
	const subs = [
		win.onDidChangeTextEditorVisibleRanges((e) => {
			if (supported(e.textEditor.document)) {
				schedule();
			}
		}),
		win.onDidChangeVisibleTextEditors(() => interrupt(0)),
		ws.onDidChangeTextDocument((e) => {
			if (supported(e.document) && e.contentChanges.length) {
				interrupt(100);
			}
		}),
		ws.onDidCloseTextDocument((d) => pages.delete(d)),
		v.commands.registerCommand("luaProbe.colors", async () => {
			await pref.toggle("fixedColors", setting);
			refreshColors();
		}),
		ws.onDidChangeConfiguration((e) => {
			if (e.affectsConfiguration(setting)) {
				refreshColors();
			}
		}),
	];
	function refreshColors() {
		enabled = pref.read("fixedColors", setting);
		interrupt(0);
		if (!enabled) {
			for (const editor of win.visibleTextEditors) {
				if (painted.has(editor)) {
					draw(editor, []);
				}
			}
			painted = new WeakMap<V.TextEditor, number[][]>();
		}
		client.trace?.(`colors ${enabled ? "on" : "off"}`);
	}
	client
		.call<{ legend: string[]; palette: Record<string, string> }>(
			"luaAnalyzer/colorPalette",
			{},
		)
		.then((result) => {
			if (disposed || !result) {
				return;
			}
			legend = result.legend;
			for (const [name, color] of Object.entries(result.palette)) {
				styles.set(
					name,
					win.createTextEditorDecorationType({
						color,
						fontStyle: "italic",
						rangeBehavior: v.DecorationRangeBehavior.ClosedClosed,
					}),
				);
			}
			schedule(0);
		})
		.catch((err) => {
			if (!disposed) {
				log(`palette error: ${err.message}`);
			}
		});
	return {
		dispose() {
			disposed = true;
			client.onNavigation = undefined;
			interrupt(0);
			for (const s of subs) {
				s.dispose();
			}
			for (const style of styles.values()) {
				style.dispose();
			}
		},
	};
};
