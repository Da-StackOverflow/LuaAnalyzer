import * as v from "vscode";
import type Client from "./client";
type Pos = { line: number; character: number };
export const diagnosticData = new WeakMap<v.Diagnostic, unknown>();
type Item = {
	data?: unknown;
	range: { start: Pos; end: Pos };
	message: string;
	code: string;
	severity: number;
	tags?: number[];
};
export type Report = {
	session: number;
	reset?: boolean;
	total: number;
	workers: number;
	failed: number;
	remaining: number;
	incremental?: boolean;
	completed?: number;
	error?: string;
	stopped?: boolean;
	uri?: string;
	version?: number | null;
	items?: Item[];
	offset: number;
	last: boolean;
};
export default function diagnostics(client: Client, log: (s: string) => void) {
	const ws = v.workspace,
		collection = v.languages.createDiagnosticCollection("LuaAnalyzer"),
		status = v.window.createStatusBarItem(v.StatusBarAlignment.Left, 19);
	const watcher = ws.createFileSystemWatcher(
		"**/*.{[lL][uU][aA],[pP][rR][oO][tT][oO]}",
	);
	const key = (uri: v.Uri) => uri.fsPath.toLowerCase();
	const open = new Map(ws.textDocuments.map((d) => [key(d.uri), d]));
	const changes = new Map<string, { uri: string; type: number }>();
	const parts = new Map<string, v.Diagnostic[]>();
	const pending = new Map<
		string,
		{ uri: v.Uri; items: v.Diagnostic[]; version?: number | null }
	>();
	let session = 0,
		watchTimer: NodeJS.Timeout | undefined,
		paintTimer: NodeJS.Timeout | undefined;
	function flush() {
		paintTimer = undefined;
		const batch: [v.Uri, v.Diagnostic[]][] = [];
		let count = 0;
		for (const [k, r] of pending) {
			pending.delete(k);
			const d = open.get(k);
			if (r.version != null ? d?.version !== r.version : d?.isDirty) {
				continue;
			}
			batch.push([d?.uri ?? r.uri, r.items]);
			count += r.items.length;
			if (batch.length >= 25 || count >= 300) {
				break;
			}
		}
		if (batch.length) {
			collection.set(batch);
		}
		if (pending.size) {
			paintTimer = setTimeout(flush, 8);
		}
	}
	function watch(uri: v.Uri, type: number) {
		const k = key(uri);
		if (type === 3) {
			collection.delete(uri);
			pending.delete(k);
			parts.delete(k);
		}
		changes.set(k, { uri: uri.toString(), type });
		watchTimer ??= setTimeout(() => {
			watchTimer = undefined;
			client.notify("workspace/didChangeWatchedFiles", {
				changes: [...changes.values()],
			});
			changes.clear();
		}, 40);
	}
	client.onDiagnostics = (r) => {
		if (r.session < session) {
			return;
		}
		if (r.reset) {
			session = r.session;
			parts.clear();
			pending.clear();
			collection.clear();
			status.text = `Lua 诊断: 准备 ${r.total}`;
			status.show();
			client.trace?.(`diagnostics start total=${r.total} workers=${r.workers}`);
			return;
		}
		if (r.error) {
			log(`diagnostics failed ${r.error}`);
			status.text = "Lua 诊断: 出错";
			status.show();
			return;
		}
		if (!r.uri || !r.items) {
			status.text = `${r.incremental ? "Lua 增量诊断" : "Lua 诊断"}: ${r.total - r.remaining}/${r.total}`;
			if (r.remaining > 1) {
				status.show();
			}
			if (!r.remaining) {
				if (r.failed) {
					status.text = `Lua 诊断: ${r.failed} 个失败`;
				} else {
					status.hide();
				}
			}
			client.trace?.(
				`diagnostics ${r.incremental ? "incremental" : "initial"} completed=${r.completed} remaining=${r.remaining} failed=${r.failed}`,
			);
			return;
		}
		const uri = v.Uri.parse(r.uri),
			k = key(uri),
			d = open.get(k);
		if (r.version != null ? d?.version !== r.version : d?.isDirty) {
			parts.delete(k);
			return;
		}
		const items = r.offset ? parts.get(k) : [];
		if (!items || items.length !== r.offset) {
			return;
		}
		for (const x of r.items) {
			const { start: a, end: b } = x.range;
			const item = new v.Diagnostic(
				new v.Range(a.line, a.character, b.line, b.character),
				x.message,
				x.severity - 1,
			);
			item.code = x.code;
			if (x.data != null) {
				diagnosticData.set(item, x.data);
			}
			item.source = "LuaAnalyzer";
			item.tags = x.tags;
			items.push(item);
		}
		if (!r.last) {
			parts.set(k, items);
			return;
		}
		parts.delete(k);
		pending.set(k, { uri, version: r.version, items });
		paintTimer ??= setTimeout(flush, 0);
	};
	const subs = [
		collection,
		status,
		watcher,
		watcher.onDidCreate((u) => watch(u, 1)),
		watcher.onDidChange((u) => watch(u, 2)),
		watcher.onDidDelete((u) => watch(u, 3)),
		ws.onDidOpenTextDocument((d) => open.set(key(d.uri), d)),
		ws.onDidCloseTextDocument((d) => open.delete(key(d.uri))),
		ws.onDidChangeTextDocument((e) => {
			if (e.contentChanges.length && /\.lua$/i.test(e.document.fileName)) {
				const k = key(e.document.uri);
				parts.delete(k);
				pending.delete(k);
				collection.delete(e.document.uri);
			}
		}),
	];
	client.notify("luaAnalyzer/startDiagnostics", {});
	return {
		dispose() {
			client.onDiagnostics = undefined;
			clearTimeout(watchTimer);
			clearTimeout(paintTimer);
			for (const sub of subs) {
				sub.dispose();
			}
		},
	};
}
