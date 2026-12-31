import * as v from "vscode";
import type Client from "./client";
import { diagnosticData } from "./diagnostics";

type Pos = { line: number; character: number };
type Span = { start: Pos; end: Pos };
type Edit = { range: Span; newText: string };
type Changes = { changes?: Record<string, Edit[]> };
type Command = { command: string; arguments: unknown[] };
type Action = { title: string; edit?: Changes; command?: Command };
const pos = ({ line, character }: Pos) => ({ line, character });
const span = (r: Span) => ({ start: pos(r.start), end: pos(r.end) });
const valid = (doc: v.TextDocument, version: number) =>
	!doc.isClosed && doc.version === version;
function edits(doc: v.TextDocument, raw: Edit[]) {
	const result: v.TextEdit[] = [];
	for (const e of raw) {
		const { start: a, end: b } = e.range;
		if (
			![a.line, a.character, b.line, b.character].every(
				(n) => Number.isSafeInteger(n) && n >= 0,
			) ||
			typeof e.newText !== "string"
		) {
			return;
		}
		const r = new v.Range(a.line, a.character, b.line, b.character);
		if (
			r.start.line !== a.line ||
			r.start.character !== a.character ||
			!doc.validateRange(r).isEqual(r)
		) {
			return;
		}
		if (doc.getText(r) !== e.newText) {
			result.push(v.TextEdit.replace(r, e.newText));
		}
	}
	result.sort((a, b) => a.range.start.compareTo(b.range.start));
	for (let i = 1; i < result.length; i++) {
		if (result[i].range.start.isBefore(result[i - 1].range.end)) {
			return;
		}
	}
	return result;
}
function workspaceEdit(doc: v.TextDocument, raw: Changes) {
	const entries = Object.entries(raw.changes ?? {});
	if (entries.length !== 1 || entries[0][0] !== doc.uri.toString()) {
		return;
	}
	const changes = edits(doc, entries[0][1]);
	if (!changes?.length) {
		return;
	}
	const edit = new v.WorkspaceEdit();
	edit.set(doc.uri, changes);
	return edit;
}
export default function editing(client: Client) {
	const selector = [
		{ scheme: "file", language: "lua" },
		{ scheme: "file", pattern: "**/*.[lL][uU][aA]" },
	];
	const quick = v.CodeActionKind.QuickFix;
	const fixId = "luaProbe.applyQuickFix";
	async function format(
		doc: v.TextDocument,
		options: v.FormattingOptions,
		token: v.CancellationToken,
		method: string,
		extra: object = {},
	) {
		const version = doc.version;
		const raw = await client.call<Edit[]>(
			"textDocument/" + method,
			{
				textDocument: { uri: doc.uri.toString() },
				options: {
					tabSize: options.tabSize,
					insertSpaces: options.insertSpaces,
				},
				...extra,
			},
			token,
		);
		if (!raw || !valid(doc, version) || token.isCancellationRequested) {
			return;
		}
		return edits(doc, raw);
	}
	return [
		v.languages.registerDocumentFormattingEditProvider(selector, {
			provideDocumentFormattingEdits: (d, o, t) =>
				format(d, o, t, "formatting"),
		}),
		v.languages.registerDocumentRangeFormattingEditProvider(selector, {
			provideDocumentRangeFormattingEdits: (d, r, o, t) =>
				format(d, o, t, "rangeFormatting", { range: span(r) }),
		}),
		v.languages.registerOnTypeFormattingEditProvider(
			selector,
			{
				provideOnTypeFormattingEdits: (d, p, ch, o, t) =>
					format(d, o, t, "onTypeFormatting", { position: pos(p), ch }),
			},
			"\n",
		),
		v.commands.registerCommand(
			fixId,
			async (doc: v.TextDocument, version: number, action: Action) => {
				if (!valid(doc, version)) {
					return v.window.showWarningMessage(
						"文档已变化，请重新选择快速修复。",
					);
				}
				let raw = action.edit;
				if (action.command) {
					const { command, arguments: args } = action.command;
					if (
						command !== "emmy.disable.code" ||
						!Array.isArray(args) ||
						!(args[0] === "line" || args[0] === "file") ||
						args[1] !== doc.uri.toString()
					) {
						return;
					}
					raw =
						(await client.call<Changes>("workspace/executeCommand", {
							command,
							arguments: args,
						})) ?? undefined;
				}
				const edit =
					raw && valid(doc, version) ? workspaceEdit(doc, raw) : undefined;
				if (!edit || !(await v.workspace.applyEdit(edit))) {
					v.window.showWarningMessage("修复未应用，请重新检查当前诊断。");
				}
			},
		),
		v.languages.registerCodeActionsProvider(
			selector,
			{
				async provideCodeActions(doc, r, context, token) {
					if (context.only && !context.only.contains(quick)) {
						return [];
					}
					const version = doc.version,
						uri = doc.uri.toString();
					const diagnostics = context.diagnostics.filter(
						(d) =>
							d.source === "LuaAnalyzer" &&
							typeof d.code === "string" &&
							d.range.intersection(r) &&
							doc.validateRange(d.range).isEqual(d.range),
					);
					if (!diagnostics.length) {
						return [];
					}
					const raw = await client.call<Action[]>(
						"textDocument/codeAction",
						{
							textDocument: { uri },
							range: span(r),
							context: {
								only: ["quickfix"],
								diagnostics: diagnostics.map((d) => ({
									range: span(d.range),
									code: d.code,
									message: d.message,
									severity: d.severity + 1,
									source: d.source,
									data: diagnosticData.get(d),
								})),
							},
						},
						token,
					);
					if (!raw || token.isCancellationRequested || !valid(doc, version)) {
						return;
					}
					const result: v.CodeAction[] = [];
					const seen = new Set<string>();
					for (const a of raw) {
						let title = a.title,
							key: string;
						if (a.command) {
							const { command, arguments: args } = a.command;
							if (
								command !== "emmy.disable.code" ||
								args[1] !== uri ||
								!(args[0] === "line" || args[0] === "file")
							) {
								continue;
							}
							const line = (args[2] as Span).start.line;
							title =
								args[0] === "line"
									? `仅在第 ${line + 1} 行禁用 ${args[3]}`
									: `在当前文件禁用 ${args[3]}`;
							key = title;
						} else if (a.edit && workspaceEdit(doc, a.edit)) {
							key = JSON.stringify(a.edit);
						} else {
							continue;
						}
						if (seen.has(key)) {
							continue;
						}
						seen.add(key);
						const fix = new v.CodeAction(title, quick);
						fix.command = {
							title,
							command: fixId,
							arguments: [doc, version, a],
						};
						fix.isPreferred = !!a.edit;
						result.push(fix);
					}
					return result;
				},
			},
			{ providedCodeActionKinds: [quick] },
		),
	];
}
