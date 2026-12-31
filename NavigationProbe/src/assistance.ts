import * as v from "vscode";
import type Client from "./client";

const documentationFormat = ["markdown", "plaintext"];
export const capabilities = {
	completion: {
		contextSupport: true,
		completionItem: {
			snippetSupport: true,
			documentationFormat,
			labelDetailsSupport: true,
			resolveSupport: { properties: ["detail", "documentation"] },
		},
	},
	signatureHelp: {
		signatureInformation: {
			documentationFormat,
			parameterInformation: { labelOffsetSupport: true },
			activeParameterSupport: true,
		},
	},
};
type Provider = { triggerCharacters: string[]; retriggerCharacters?: string[] };
export type ServerInfo = {
	capabilities: {
		completionProvider: Provider;
		signatureHelpProvider: Provider;
	};
};
type Doc = string | { kind: string; value: string };
type Pos = { line: number; character: number };
type Edit = { range: { start: Pos; end: Pos }; newText: string };
type Item = {
	label: string;
	kind?: number;
	labelDetails?: { detail?: string; description?: string };
	detail?: string;
	documentation?: Doc;
	data?: unknown;
	insertText?: string;
	insertTextFormat?: number;
	textEdit?: Edit;
	sortText?: string;
	filterText?: string;
	preselect?: boolean;
	deprecated?: boolean;
	tags?: number[];
	command?: {
		command: string;
		arguments: [string, string, Pos, string, string];
	};
};
type Signature = {
	label: string;
	documentation?: Doc;
	activeParameter?: number;
	parameters?: { label: string | [number, number]; documentation?: Doc }[];
};
const documentation = (doc?: Doc) =>
	!doc || typeof doc === "string"
		? doc
		: doc.kind === "markdown"
			? new v.MarkdownString(doc.value)
			: doc.value;
const range = ({ start: a, end: b }: Edit["range"]) =>
	new v.Range(a.line, a.character, b.line, b.character);
const params = (d: v.TextDocument, p: Pos) => ({
	textDocument: { uri: d.uri.toString() },
	position: { line: p.line, character: p.character },
});
const kinds = [
	"Text",
	"Text",
	"Method",
	"Function",
	"Constructor",
	"Field",
	"Variable",
	"Class",
	"Interface",
	"Module",
	"Property",
	"Unit",
	"Value",
	"Enum",
	"Keyword",
	"Snippet",
	"Color",
	"File",
	"Reference",
	"Folder",
	"EnumMember",
	"Constant",
	"Struct",
	"Event",
	"Operator",
	"TypeParameter",
] as const;
const importId = "luaAnalyzer.acceptImport";
export function assistance(
	client: Client,
	info: ServerInfo,
	log: (msg: string) => void,
) {
	const selector: v.DocumentSelector = [
		{ scheme: "file", language: "lua" },
		{ scheme: "file", pattern: "**/*.[lL][uU][aA]" },
	];
	const originals = new WeakMap<
		v.CompletionItem,
		{ raw: Item; doc: v.TextDocument; version: number }
	>();
	const { completionProvider, signatureHelpProvider } = info.capabilities;
	const accept = v.commands.registerCommand(
		importId,
		async (args: NonNullable<Item["command"]>["arguments"], label: string) => {
			const doc = v.window.activeTextEditor?.document;
			if (!doc || doc.uri.toString() !== args[0] || doc.isClosed) {
				return;
			}
			const version = doc.version;
			const pos = args[2];
			if (
				pos.line >= doc.lineCount ||
				!doc.lineAt(pos.line).text.slice(pos.character).startsWith(label)
			) {
				return;
			}
			try {
				const result = await client.call<{ changes?: Record<string, Edit[]> }>(
					"workspace/executeCommand",
					{ command: "emmy.auto.require", arguments: args },
				);
				const edits = result?.changes?.[args[0]];
				if (!edits?.length) {
					return;
				}
				if (doc.version !== version || doc.isClosed) {
					throw Error("文档已变化，未应用过期导入");
				}
				const change = new v.WorkspaceEdit();
				for (const edit of edits) {
					change.replace(doc.uri, range(edit.range), edit.newText);
				}
				if (!(await v.workspace.applyEdit(change))) {
					throw Error("编辑器拒绝了导入操作");
				}
			} catch (err) {
				log(String(err));
				void v.window.showWarningMessage(
					`LuaAnalyzer 自动导入失败：${String(err)}`,
				);
			}
		},
	);
	const completion = v.languages.registerCompletionItemProvider(
		selector,
		{
			async provideCompletionItems(doc, p, token, context) {
				const version = doc.version;
				const response = await client.call<{
					items: Item[];
					isIncomplete?: boolean;
				}>(
					"textDocument/completion",
					{
						...params(doc, p),
						context: {
							triggerKind: context.triggerKind + 1,
							triggerCharacter: context.triggerCharacter,
						},
					},
					token,
				);
				if (
					!response ||
					token.isCancellationRequested ||
					doc.isClosed ||
					doc.version !== version
				) {
					return;
				}
				const items = response.items.map((raw) => {
					const item = new v.CompletionItem(
						raw.labelDetails
							? { label: raw.label, ...raw.labelDetails }
							: raw.label,
						v.CompletionItemKind[kinds[raw.kind ?? 1] ?? "Text"],
					);
					item.detail = raw.detail;
					item.documentation = documentation(raw.documentation);
					item.filterText = raw.filterText;
					item.sortText = raw.sortText;
					item.preselect = raw.preselect;
					if (raw.deprecated || raw.tags?.includes(1)) {
						item.tags = [v.CompletionItemTag.Deprecated];
					}
					const text = raw.textEdit?.newText ?? raw.insertText ?? raw.label;
					item.insertText =
						raw.insertTextFormat === 2 ? new v.SnippetString(text) : text;
					if (raw.textEdit) {
						item.range = range(raw.textEdit.range);
					}
					if (
						raw.command?.command === "emmy.auto.require" &&
						raw.command.arguments[0] === doc.uri.toString()
					) {
						const args = [...raw.command.arguments];
						if (!args[4]) {
							args[3] = raw.label;
						}
						item.command = {
							command: importId,
							title: "自动导入",
							arguments: [args, raw.label],
						};
					}
					if (raw.data) {
						originals.set(item, { raw, doc, version });
					}
					return item;
				});
				return new v.CompletionList(items, !!response.isIncomplete);
			},
			async resolveCompletionItem(item, token) {
				const record = originals.get(item);
				if (
					!record ||
					record.doc.isClosed ||
					record.doc.version !== record.version
				) {
					return item;
				}
				const result = await client.call<Item>(
					"completionItem/resolve",
					record.raw,
					token,
				);
				if (
					result &&
					!token.isCancellationRequested &&
					!record.doc.isClosed &&
					record.doc.version === record.version
				) {
					item.detail = result.detail ?? item.detail;
					item.documentation =
						documentation(result.documentation) ?? item.documentation;
					if (record.raw.command && !result.command) {
						item.command = undefined;
					}
				}
				return item;
			},
		},
		...completionProvider.triggerCharacters,
	);
	const signature = v.languages.registerSignatureHelpProvider(
		selector,
		{
			async provideSignatureHelp(doc, p, token) {
				const version = doc.version;
				const result = await client.call<{
					signatures: Signature[];
					activeSignature?: number;
					activeParameter?: number;
				}>("textDocument/signatureHelp", params(doc, p), token);
				if (
					!result?.signatures.length ||
					token.isCancellationRequested ||
					doc.version !== version ||
					doc.isClosed
				) {
					return;
				}
				const help = new v.SignatureHelp();
				help.signatures = result.signatures.map((raw) => {
					const s = new v.SignatureInformation(
						raw.label,
						documentation(raw.documentation),
					);
					s.parameters = (raw.parameters ?? []).map(
						(x) =>
							new v.ParameterInformation(
								x.label,
								documentation(x.documentation),
							),
					);
					s.activeParameter = raw.activeParameter;
					return s;
				});
				help.activeSignature = result.activeSignature ?? 0;
				help.activeParameter =
					help.signatures[help.activeSignature]?.activeParameter ??
					result.activeParameter ??
					0;
				return help;
			},
		},
		{
			triggerCharacters: signatureHelpProvider.triggerCharacters,
			retriggerCharacters: signatureHelpProvider.retriggerCharacters ?? [],
		},
	);
	return [accept, completion, signature];
}
