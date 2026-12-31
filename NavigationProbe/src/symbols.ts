import * as v from "vscode";
import type Client from "./client";

type Point = { line: number; character: number };
type Span = { start: Point; end: Point };
type Hit = { uri: string; range: Span };
type Edit = { range: Span; newText: string };
type Changes = { changes: Record<string, Edit[]> };
const range = ({ start: a, end: b }: Span) =>
	new v.Range(a.line, a.character, b.line, b.character);
const key = (uri: v.Uri) =>
	process.platform === "win32" ? uri.fsPath.toLowerCase() : uri.fsPath;
const params = (d: v.TextDocument, p: v.Position) => ({
	textDocument: { uri: d.uri.toString() },
	position: { line: p.line, character: p.character },
});
const current = (d: v.TextDocument, version: number, t: v.CancellationToken) =>
	!t.isCancellationRequested && !d.isClosed && d.version === version;
export default function symbols(client: Client, selector: v.DocumentSelector) {
	const references = v.languages.registerReferenceProvider(selector, {
		async provideReferences(d, p, context, token) {
			const version = d.version;
			const hits = await client.call<Hit[]>(
				"textDocument/references",
				{
					...params(d, p),
					context: { includeDeclaration: context.includeDeclaration },
				},
				token,
			);
			if (!hits || !current(d, version, token)) {
				return;
			}
			const seen = new Set<string>();
			const result: v.Location[] = [];
			for (const hit of hits) {
				const uri = v.Uri.parse(hit.uri);
				const { start: a, end: b } = hit.range;
				const id = `${key(uri)}:${a.line}:${a.character}:${b.line}:${b.character}`;
				if (uri.scheme === "file" && !seen.has(id)) {
					seen.add(id);
					result.push(new v.Location(uri, range(hit.range)));
				}
			}
			return result;
		},
	});
	const highlights = v.languages.registerDocumentHighlightProvider(selector, {
		async provideDocumentHighlights(d, p, token) {
			const version = d.version;
			const hits = await client.call<{ range: Span; kind?: number }[]>(
				"textDocument/documentHighlight",
				params(d, p),
				token,
			);
			if (!hits || !current(d, version, token)) {
				return;
			}
			return hits.map(
				(h) =>
					new v.DocumentHighlight(
						range(h.range),
						h.kind === 3
							? v.DocumentHighlightKind.Write
							: h.kind === 2
								? v.DocumentHighlightKind.Read
								: v.DocumentHighlightKind.Text,
					),
			);
		},
	});
	const rename = v.languages.registerRenameProvider(selector, {
		async prepareRename(d, p, token) {
			const version = d.version;
			const span = await client.call<Span>(
				"textDocument/prepareRename",
				params(d, p),
				token,
			);
			if (!current(d, version, token)) {
				return;
			}
			if (!span) {
				throw Error("此位置没有可安全重命名的符号");
			}
			const selection = range(span);
			if (
				selection.isEmpty ||
				!selection.contains(p) ||
				!d.validateRange(selection).isEqual(selection)
			) {
				throw Error("无法确定符号范围");
			}
			return { range: selection, placeholder: d.getText(selection) };
		},
		async provideRenameEdits(d, p, newName, token) {
			const version = d.version;
			if (!newName.trim() || newName.trim() !== newName) {
				throw Error("请输入有效的符号名称");
			}
			const before = new Map(
				v.workspace.textDocuments
					.filter((x) => x.uri.scheme === "file")
					.map((x) => [key(x.uri), { doc: x, version: x.version }]),
			);
			const result = await client.call<Changes>(
				"textDocument/rename",
				{ ...params(d, p), newName },
				token,
			);
			if (!current(d, version, token)) {
				return;
			}
			if (!result?.changes) {
				throw Error("无法重命名，请检查名称、作用域及符号冲突");
			}
			const open = new Map(
				v.workspace.textDocuments
					.filter((x) => x.uri.scheme === "file")
					.map((x) => [key(x.uri), x]),
			);
			const edit = new v.WorkspaceEdit();
			for (const [path, changes] of Object.entries(result.changes)) {
				const uri = v.Uri.parse(path);
				const id = key(uri);
				const doc = open.get(id);
				const previous = before.get(id);
				if (
					uri.scheme !== "file" ||
					previous?.doc !== doc ||
					previous?.version !== doc?.version
				) {
					throw Error("目标文档已变化，请重新执行重命名");
				}
				let last: v.Range | undefined;
				for (const change of changes.sort(
					(a, b) =>
						a.range.start.line - b.range.start.line ||
						a.range.start.character - b.range.start.character,
				)) {
					const r = range(change.range);
					if (
						(doc && !doc.validateRange(r).isEqual(r)) ||
						(last && last.end.isAfter(r.start))
					) {
						throw Error("重命名范围无效或重叠，已取消全部修改");
					}
					edit.replace(doc?.uri ?? uri, r, change.newText);
					last = r;
				}
			}
			if (!edit.size) {
				throw Error("没有可修改的引用");
			}
			return edit;
		},
	});
	return [references, highlights, rename];
}
