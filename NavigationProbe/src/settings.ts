import * as v from "vscode";
export const config = () => v.workspace.getConfiguration("luaAnalyzer");
export function switches(state: v.Memento) {
	function read(key: string, legacy: string) {
		const option = config().get<string>(key, "remember");
		return option === "remember"
			? state.get<boolean>(legacy, true)
			: option === "on";
	}
	async function toggle(key: string, legacy: string) {
		const next = !read(key, legacy);
		if (config().get<string>(key, "remember") === "remember") {
			await state.update(legacy, next);
		} else {
			const choice = await v.window.showInformationMessage(
				"此开关由 LuaAnalyzer 设置固定。要恢复为工作区记忆模式，请在设置中选择 remember。",
				"打开设置",
			);
			if (choice) {
				await v.commands.executeCommand(
					"workbench.action.openSettings",
					"luaAnalyzer." + key,
				);
			}
		}
	}
	return { read, toggle };
}
export function optional(key: string, create: () => v.Disposable[]) {
	let current: v.Disposable | undefined;
	function refresh() {
		if (config().get<boolean>(key, true)) {
			current ??= v.Disposable.from(...create());
		} else {
			current?.dispose();
			current = undefined;
		}
	}
	refresh();
	return v.Disposable.from(
		v.workspace.onDidChangeConfiguration((e) => {
			if (e.affectsConfiguration("luaAnalyzer." + key)) {
				refresh();
			}
		}),
		new v.Disposable(() => current?.dispose()),
	);
}
