import * as v from "vscode";
import type Client from "./client";
import { switches } from "./settings";

type Pos = { line: number; character: number };
type Span = { start: Pos; end: Pos };
type Hit = { uri: string; range: Span };
type Hint = {
	position: Pos;
	label: string | { value: string; location?: Hit }[];
	kind: number;
	paddingLeft?: boolean;
	paddingRight?: boolean;
	tooltip?: string;
};
type Lens = { range: Span; command: { arguments: [string, Pos, Hit[]] } };
const pos = (p: Pos) => new v.Position(p.line, p.character);
const range = (r: Span) => new v.Range(pos(r.start), pos(r.end));
const location = (h: Hit) => new v.Location(v.Uri.parse(h.uri), range(h.range));
function render(h: Hint) {
	const label =
		typeof h.label === "string"
			? h.label
			: h.label.map((p) => {
					const part = new v.InlayHintLabelPart(p.value);
					if (p.location) {
						part.location = location(p.location);
					}
					return part;
				});
	const item = new v.InlayHint(
		pos(h.position),
		label,
		h.kind === 2 ? v.InlayHintKind.Parameter : v.InlayHintKind.Type,
	);
	item.paddingLeft = h.paddingLeft;
	item.paddingRight = h.paddingRight;
	item.tooltip = h.tooltip;
	return item;
}
export default function annotations(client: Client, state: v.Memento) {
	const selector = [
		{ scheme: "file", language: "lua" },
		{ scheme: "file", pattern: "**/*.[lL][uU][aA]" },
	];
	const hints = new v.EventEmitter<void>(),
		lenses = new v.EventEmitter<void>();
	const pref = switches(state);
	let showHints = pref.read("inlayHints", "luaProbe.hints"),
		showLenses = pref.read("codeLens", "luaProbe.lenses");
	function refresh() {
		showHints = pref.read("inlayHints", "luaProbe.hints");
		showLenses = pref.read("codeLens", "luaProbe.lenses");
		invalidate();
	}
	let revision = 0,
		timer: NodeJS.Timeout | undefined;
	const active = new Set<v.CancellationTokenSource>();
	function invalidate() {
		revision++;
		for (const source of active) {
			source.cancel();
		}
		clearTimeout(timer);
		timer = setTimeout(() => {
			hints.fire();
			lenses.fire();
		}, 450);
	}
	client.onAnnotationChange = invalidate;
	client.onInteractive = () => {
		if (active.size) {
			invalidate();
		}
	};
	const fresh = (doc: v.TextDocument) => {
		const version = doc.version,
			stamp = revision;
		return () => !doc.isClosed && doc.version === version && revision === stamp;
	};
	async function load<T>(
		doc: v.TextDocument,
		token: v.CancellationToken,
		method: string,
		extra: object,
		delay: number,
	) {
		const valid = fresh(doc);
		await new Promise<void>((resolve) => setTimeout(resolve, delay));
		if (!valid() || token.isCancellationRequested) {
			return;
		}
		const source = new v.CancellationTokenSource();
		active.add(source);
		const sub = token.onCancellationRequested(() => source.cancel());
		try {
			const data = await client.call<T[]>(
				method,
				{ textDocument: { uri: doc.uri.toString() }, ...extra },
				source.token,
			);
			if (valid() && !source.token.isCancellationRequested) {
				return data ?? [];
			}
		} finally {
			sub.dispose();
			active.delete(source);
			source.dispose();
		}
	}
	const originals = new WeakMap<
		v.InlayHint,
		{ raw: Hint; valid: () => boolean }
	>();
	return [
		hints,
		lenses,
		new v.Disposable(() => {
			client.onInteractive = client.onAnnotationChange = undefined;
			clearTimeout(timer);
			for (const s of active) {
				s.cancel();
			}
		}),
		v.workspace.onDidChangeConfiguration((e) => {
			if (
				e.affectsConfiguration("luaAnalyzer.inlayHints") ||
				e.affectsConfiguration("luaAnalyzer.codeLens")
			) {
				refresh();
			}
		}),
		v.commands.registerCommand("luaProbe.hints", async () => {
			await pref.toggle("inlayHints", "luaProbe.hints");
			refresh();
		}),
		v.commands.registerCommand("luaProbe.lenses", async () => {
			await pref.toggle("codeLens", "luaProbe.lenses");
			refresh();
		}),
		v.languages.registerInlayHintsProvider(selector, {
			onDidChangeInlayHints: hints.event,
			async provideInlayHints(doc, r, token) {
				if (!showHints) {
					return [];
				}
				const valid = fresh(doc);
				const data = await load<Hint>(
					doc,
					token,
					"textDocument/inlayHint",
					{ range: { start: r.start, end: r.end } },
					90,
				);
				if (!valid() || !showHints) {
					return [];
				}
				return data?.map((raw) => {
					const item = render(raw);
					originals.set(item, { raw, valid });
					return item;
				});
			},
			async resolveInlayHint(item, token) {
				const saved = originals.get(item);
				if (!saved?.valid()) {
					return;
				}
				const raw = await client.call<Hint>(
					"inlayHint/resolve",
					saved.raw,
					token,
				);
				if (raw && saved.valid() && !token.isCancellationRequested) {
					const resolved = render(raw);
					item.tooltip = resolved.tooltip;
					item.label = resolved.label;
					return item;
				}
			},
		}),
		v.commands.registerCommand(
			"luaProbe.peekReferences",
			(open: () => unknown) => open(),
		),
		v.languages.registerCodeLensProvider(selector, {
			onDidChangeCodeLenses: lenses.event,
			async provideCodeLenses(doc, token) {
				if (!showLenses) {
					return [];
				}
				const valid = fresh(doc);
				const data = await load<Lens>(
					doc,
					token,
					"textDocument/codeLens",
					{},
					280,
				);
				if (!valid() || !showLenses) {
					return [];
				}
				return data?.map((l) => {
					const span = range(l.range),
						hits = l.command.arguments[2];
					const open = () => {
						if (!valid()) {
							lenses.fire();
							return;
						}
						if (!hits.length) {
							return v.window.showInformationMessage("未找到该函数的引用");
						}
						return v.commands.executeCommand(
							"editor.action.showReferences",
							doc.uri,
							span.start,
							hits.map(location),
						);
					};
					return new v.CodeLens(span, {
						title: `${hits.length} 处引用`,
						command: "luaProbe.peekReferences",
						arguments: [open],
					});
				});
			},
		}),
	];
}
