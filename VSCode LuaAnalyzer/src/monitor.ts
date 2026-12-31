import * as v from "vscode";
import { config } from "./settings";
import type Client from "./client";
export default function monitor(log?: (s: string) => void) {
	const panel = v.window.createOutputChannel("LuaAnalyzer 性能统计");
	const bar = v.window.createStatusBarItem(v.StatusBarAlignment.Left, 18);
	bar.command = "luaProbe.performance";
	const data = new Map<
		string,
		{ ok: number; cancel: number; error: number; times: number[] }
	>();
	let enabled = true,
		visible = false,
		limit = 200,
		lag = 0,
		peak = 0,
		client: Client | undefined;
	function refresh() {
		const c = config();
		enabled = c.get<boolean>("performance.enabled", true);
		visible = c.get<boolean>("performance.statusBar", false);
		limit = c.get<number>("performance.slowMs", 200);
		if (!enabled || !visible) {
			bar.hide();
		}
	}
	refresh();
	function record(
		method: string,
		ms: number,
		outcome: "ok" | "cancel" | "error",
	) {
		if (!enabled) {
			return;
		}
		let row = data.get(method);
		if (!row) {
			row = { ok: 0, error: 0, cancel: 0, times: [] };
			data.set(method, row);
		}
		row[outcome]++;
		if (outcome !== "ok") {
			return;
		}
		row.times[(row.ok - 1) % 256] = ms;
		if (ms >= limit) {
			log?.(`slow ${method} ${ms.toFixed(1)}ms`);
		}
		if (
			visible &&
			(method === "textDocument/hover" || method === "textDocument/definition")
		) {
			bar.text = `Lua ${method.endsWith("hover") ? "Hover" : "F12"} ${ms.toFixed(1)} ms`;
			bar.tooltip = "点击查看 LuaAnalyzer 性能统计";
			bar.show();
		}
	}
	function show() {
		panel.clear();
		panel.appendLine(
			`LuaAnalyzer · ${enabled ? "统计中" : "已暂停"} · ${new Date().toLocaleString()} · PID ${client?.proc.pid ?? "-"} · 等待 ${client?.pending.size ?? 0} · 峰值 ${peak}`,
		);
		panel.appendLine(
			`宿主最大定时器延迟 ${lag.toFixed(1)} ms；按方法保留最近 256 次成功往返，慢请求 ≥ ${limit} ms。`,
		);
		panel.appendLine(
			"方法                                成功   取消   错误     P50     P95     最大    慢请求",
		);
		for (const [method, row] of [...data].sort(([a], [b]) =>
			a.localeCompare(b),
		)) {
			const t = row.times.slice().sort((a, b) => a - b);
			const pct = (p: number) =>
				t.length ? t[Math.ceil(t.length * p) - 1].toFixed(2) : "-";
			panel.appendLine(
				method.padEnd(34) +
					[row.ok, row.cancel, row.error]
						.map((n) => String(n).padStart(6))
						.join("") +
					[
						pct(0.5),
						pct(0.95),
						pct(1),
						String(t.filter((n) => n >= limit).length),
					]
						.map((n) => n.padStart(9))
						.join(""),
			);
		}
		panel.show(true);
	}
	const subs = v.Disposable.from(
		panel,
		bar,
		v.workspace.onDidChangeConfiguration((e) => {
			if (e.affectsConfiguration("luaAnalyzer.performance")) {
				refresh();
			}
		}),
		v.commands.registerCommand("luaProbe.performance", show),
		v.commands.registerCommand("luaProbe.resetPerformance", () => {
			data.clear();
			lag = peak = 0;
			bar.hide();
			show();
		}),
	);
	return {
		attach(c: Client) {
			client = c;
			c.onResult = record;
		},
		tick(delay: number) {
			if (enabled) {
				lag = Math.max(lag, delay);
				peak = Math.max(peak, client?.pending.size ?? 0);
			}
		},
		dispose() {
			if (client) {
				client.onResult = undefined;
			}
			subs.dispose();
		},
	};
}
