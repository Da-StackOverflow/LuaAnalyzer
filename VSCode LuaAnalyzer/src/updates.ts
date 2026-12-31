import * as v from "vscode";
import { readFile, stat } from "node:fs/promises";
import { createHash } from "node:crypto";
import { join } from "node:path";
import { config } from "./settings";
const root = "D:/CSharp/LuaAnalyzer/VSCode LuaAnalyzer";
function newer(candidate: string, current: string) {
	const a = candidate.split(".").map(Number),
		b = current.split(".").map(Number);
	for (let i = 0; i < 3; i++) {
		if (a[i] !== b[i]) {
			return a[i] > b[i];
		}
	}
	return false;
}
export default function updates(
	ctx: v.ExtensionContext,
	log: (s: string) => void,
	trace?: (s: string) => void,
) {
	const current: string = ctx.extension.packageJSON.version;
	let busy = false,
		disposed = false,
		notified = "",
		installed = "";
	const mode = () => config().get<string>("updateMode", "notify");
	async function check(manual = false) {
		if (disposed || busy || (!manual && mode() === "off")) {
			return;
		}
		busy = true;
		try {
			const manifest = join(root, "release.json");
			if ((await stat(manifest)).size > 2048) {
				throw Error("发布清单过大");
			}
			const { id, version, sha256 } = JSON.parse(
				await readFile(manifest, "utf8"),
			);
			if (
				id !== ctx.extension.id ||
				typeof version !== "string" ||
				!/^(0|[1-9]\d{0,7})\.(0|[1-9]\d{0,7})\.(0|[1-9]\d{0,7})$/.test(
					version,
				) ||
				typeof sha256 !== "string" ||
				!/^[a-f0-9]{64}$/.test(sha256)
			) {
				throw Error("发布清单无效");
			}
			if (!newer(version, current) || installed === version) {
				if (manual) {
					void v.window.showInformationMessage(
						installed === version
							? `LuaAnalyzer ${version} 已安装，重载后生效`
							: `LuaAnalyzer ${current} 没有可用的本地更新`,
					);
				}
				return;
			}
			if (disposed || (!manual && mode() === "off")) {
				return;
			}
			if (manual || mode() !== "auto") {
				if (!manual && notified === version) {
					return;
				}
				notified = version;
				if (
					(await v.window.showInformationMessage(
						`LuaAnalyzer ${current} → ${version}，安装本地发布包？`,
						"安装",
						"稍后",
					)) !== "安装"
				) {
					return;
				}
			}
			const file = join(root, "lua-navigation-probe-" + version + ".vsix");
			if (
				(await stat(file)).size > 160 * 1024 * 1024 ||
				createHash("sha256")
					.update(await readFile(file))
					.digest("hex") !== sha256
			) {
				throw Error("安装包大小或校验值不匹配");
			}
			if (disposed || (!manual && mode() === "off")) {
				return;
			}
			await v.commands.executeCommand(
				"workbench.extensions.installExtension",
				v.Uri.file(file),
			);
			installed = version;
			trace?.("installed " + version);
			if (
				(await v.window.showInformationMessage(
					`LuaAnalyzer ${version} 已安装，重载窗口后生效。`,
					"重载窗口",
					"稍后",
				)) === "重载窗口"
			) {
				await v.commands.executeCommand("workbench.action.reloadWindow");
			}
		} catch (e) {
			log("update: " + String(e));
			if (manual) {
				void v.window.showWarningMessage("LuaAnalyzer 更新失败：" + String(e));
			}
		} finally {
			busy = false;
		}
	}
	const first = setTimeout(() => void check(), 15000),
		timer = setInterval(() => void check(), 30 * 60 * 1000);
	return v.Disposable.from(
		v.commands.registerCommand("luaProbe.update", () => check(true)),
		v.workspace.onDidChangeConfiguration((e) => {
			if (e.affectsConfiguration("luaAnalyzer.updateMode")) {
				notified = "";
				void check();
			}
		}),
		new v.Disposable(() => {
			disposed = true;
			clearInterval(timer);
			clearTimeout(first);
		}),
	);
}
