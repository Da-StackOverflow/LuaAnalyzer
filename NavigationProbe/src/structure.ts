import * as v from "vscode";
import type Client from "./client";
type Point = { line: number; character: number };
type Span = { start: Point; end: Point };
type Node = {
	name: string;
	kind: number;
	range: Span;
	selectionRange: Span;
	children?: Node[];
};
type Hit = {
	name: string;
	kind: number;
	containerName?: string;
	location: { uri: string; range: Span };
};
type Fold = { startLine: number; endLine: number; kind?: string };
const kind = (n: number): v.SymbolKind =>
	n >= 1 && n <= 26 ? n - 1 : v.SymbolKind.Variable;
const range = ({ start: a, end: b }: Span) =>
	new v.Range(a.line, a.character, b.line, b.character);
function symbol(n: Node): v.DocumentSymbol {
	const s = new v.DocumentSymbol(
		n.name,
		"",
		kind(n.kind),
		range(n.range),
		range(n.selectionRange),
	);
	s.children = (n.children ?? []).map(symbol);
	return s;
}
export default function structure(
	client: Client,
	selector: v.DocumentSelector,
) {
	async function load<T>(
		method: string,
		doc: v.TextDocument,
		token: v.CancellationToken,
	) {
		const version = doc.version;
		const data = await client.call<T[]>(
			method,
			{ textDocument: { uri: doc.uri.toString() } },
			token,
		);
		if (
			!token.isCancellationRequested &&
			!doc.isClosed &&
			version === doc.version
		) {
			return data ?? [];
		}
	}
	return [
		v.languages.registerDocumentSymbolProvider(selector, {
			async provideDocumentSymbols(doc, token) {
				return (
					await load<Node>("textDocument/documentSymbol", doc, token)
				)?.map(symbol);
			},
		}),
		v.languages.registerWorkspaceSymbolProvider({
			async provideWorkspaceSymbols(query, token) {
				if (!query.trim()) {
					return [];
				}
				const hits = await client.call<Hit[]>(
					"workspace/symbol",
					{ query: query.trim() },
					token,
				);
				if (!hits || token.isCancellationRequested) {
					return;
				}
				return hits.map(
					(h) =>
						new v.SymbolInformation(
							h.name,
							kind(h.kind),
							h.containerName ?? "",
							new v.Location(
								v.Uri.parse(h.location.uri),
								range(h.location.range),
							),
						),
				);
			},
		}),
		v.languages.registerFoldingRangeProvider(selector, {
			async provideFoldingRanges(doc, _context, token) {
				const folds = await load<Fold>("textDocument/foldingRange", doc, token);
				return folds
					?.filter(
						(f) =>
							f.startLine >= 0 &&
							f.endLine > f.startLine &&
							f.endLine < doc.lineCount,
					)
					.sort((a, b) => a.startLine - b.startLine || b.endLine - a.endLine)
					.map(
						(f) =>
							new v.FoldingRange(
								f.startLine,
								f.endLine,
								f.kind === "comment"
									? v.FoldingRangeKind.Comment
									: f.kind === "region"
										? v.FoldingRangeKind.Region
										: undefined,
							),
					);
			},
		}),
	];
}
