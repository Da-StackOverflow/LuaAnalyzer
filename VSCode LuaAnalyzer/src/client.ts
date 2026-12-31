"use strict";
import { spawn, ChildProcessWithoutNullStreams } from "node:child_process";
import type * as v from "vscode";
const { performance } = require("node:perf_hooks");
import { isAbsolute, join } from "node:path";
import { statSync } from "node:fs";
export function analyzerPath(extensionPath: string, override: string) {
	const custom = override.trim();
	const exe =
		custom ||
		join(extensionPath, "dist", "server", "win-x64", "LuaAnalyzer.exe");
	if (
		!isAbsolute(exe) ||
		!/\.exe$/i.test(exe) ||
		!statSync(exe, { throwIfNoEntry: false })?.isFile()
	) {
		throw Error(
			custom
				? `luaAnalyzer.analyzerPath 无效：${exe}。请指定 EXE 绝对路径，或清空设置使用内置版。`
				: `内置 Analyzer 缺失：${exe}。请重新安装插件。`,
		);
	}
	return exe;
}
export default class Client {
	proc: ChildProcessWithoutNullStreams;
	log: (s: string) => void;
	seq = 0;
	dead = false;
	closing = false;
	onResult?: (
		method: string,
		elapsed: number,
		outcome: "ok" | "error" | "cancel",
	) => void;
	onNavigation?: () => void;
	onInteractive?: () => void;
	onAnnotationChange?: () => void;
	onDiagnostics?: (data: import("./diagnostics").Report) => void;
	pending = new Map<
		number,
		{ finish: (e: unknown, value?: unknown) => void }
	>();
	constructor(
		exe: string,
		log: (s: string) => void,
		stop: (e: unknown) => void,
		readonly trace?: (s: string) => void,
	) {
		const p = (this.proc = spawn(
			exe,
			trace ? ["--lsp", "--log-level", "debug"] : [],
			{
				windowsHide: true,
				stdio: "pipe",
			},
		));
		this.log = log;
		this.pending = new Map();
		this.seq = 0;
		const fail = (e: unknown) => {
			if (this.dead) {
				return;
			}
			this.dead = true;
			for (const task of this.pending.values()) {
				task.finish(e);
			}
			if (!this.closing) {
				p.kill();
				stop(e);
			}
		};
		p.on("error", fail);
		p.stdin.on("error", fail);
		p.on("exit", (code) => fail(Error("Analyzer exit " + code)));
		p.stderr.setEncoding("utf8");
		p.stderr.on("data", (message: string) => log(message.trimEnd()));
		let buf = Buffer.alloc(0),
			length: number | null = null;
		p.stdout.on("data", (chunk) => {
			try {
				buf = buf.length ? Buffer.concat([buf, chunk]) : chunk;
				for (;;) {
					if (length === null) {
						const end = buf.indexOf("\r\n\r\n");
						if (end < 0) {
							return;
						}
						const header = buf
							.toString("ascii", 0, end)
							.match(/Content-Length:\s*(\d+)/i);
						if (!header) {
							throw Error("Invalid LSP header");
						}
						length = Number(header[1]);
						buf = buf.subarray(end + 4);
					}
					if (buf.length < length) {
						return;
					}
					const m = JSON.parse(buf.toString("utf8", 0, length));
					buf = buf.subarray(length);
					length = null;
					if (m.method) {
						if (m.method === "luaAnalyzer/diagnostics") {
							this.onDiagnostics?.(m.params);
							continue;
						}
						if (m.id != null) {
							this.write({
								id: m.id,
								error: { code: -32601, message: "Unsupported client method" },
							});
						}
					} else {
						this.pending
							.get(m.id)
							?.finish(m.error ? Error(m.error.message) : null, m.result);
					}
				}
			} catch (e) {
				fail(e);
			}
		});
		trace?.("spawn pid=" + p.pid);
	}
	write(msg: object) {
		if (this.dead) {
			return;
		}
		const body = Buffer.from(JSON.stringify({ jsonrpc: "2.0", ...msg }));
		this.proc.stdin.write(
			Buffer.concat([
				Buffer.from(`Content-Length: ${body.length}\r\n\r\n`),
				body,
			]),
		);
	}
	notify(method: string, params?: unknown) {
		if (
			method === "workspace/didChangeWorkspaceFolders" ||
			method === "workspace/didChangeWatchedFiles" ||
			(/^textDocument\/did(Open|Change|Close)$/.test(method) &&
				/\.lua$/i.test(
					(params as { textDocument: { uri: string } }).textDocument.uri,
				))
		) {
			this.onAnnotationChange?.();
		}
		this.write({ method, params });
	}
	call<T = unknown>(
		method: string,
		params: unknown,
		token?: v.CancellationToken | null,
		tag = "",
	): Promise<T | null> {
		if (this.dead) {
			return Promise.reject(Error("Analyzer offline"));
		}
		if (token?.isCancellationRequested) {
			return Promise.resolve(null);
		}
		if (
			method === "textDocument/definition" ||
			method === "textDocument/hover"
		) {
			this.onNavigation?.();
			this.onInteractive?.();
		}
		const id = ++this.seq,
			start = performance.now();
		this.trace?.(`${tag} #${id} ${method} send`);
		return new Promise<T | null>((resolve, reject) => {
			let sub: v.Disposable | undefined;
			const finish = (error: unknown, value?: unknown) => {
				if (!this.pending.delete(id)) {
					return;
				}
				clearTimeout(timer);
				sub?.dispose();
				this.onResult?.(
					method,
					performance.now() - start,
					error ? "error" : token?.isCancellationRequested ? "cancel" : "ok",
				);
				this.trace?.(
					`${tag} #${id} ${method} ${error ? "error" : token?.isCancellationRequested ? "cancel" : "reply"} ${(performance.now() - start).toFixed(1)}ms`,
				);
				if (error) {
					this.log(`${method} #${id}: ${String(error)}`);
					reject(error);
				} else {
					resolve(value as T | null);
				}
			};
			const cancel = () => this.notify("$/cancelRequest", { id });
			const timer = setTimeout(
				() => {
					cancel();
					finish(Error(method + " timeout"));
				},
				method === "initialize" ? 180000 : method === "shutdown" ? 1200 : 30000,
			);
			this.pending.set(id, { finish });
			this.write({ id, method, params });
			sub = token?.onCancellationRequested(() => {
				cancel();
				finish(null, null);
			});
		});
	}
	async close() {
		if (this.dead || this.closing) {
			return;
		}
		this.closing = true;
		try {
			await this.call("shutdown", null);
			this.notify("exit");
			this.proc.stdin.end();
		} catch {
			this.proc.kill();
		}
		setTimeout(() => {
			if (!this.dead) {
				this.proc.kill();
			}
		}, 1500).unref();
	}
}
