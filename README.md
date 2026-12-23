# Lua Analyzer (.NET)

从 [emmylua-analyzer-rust](https://github.com/EmmyLuaLs/emmylua-analyzer-rust) 按语义重写的 C# 版本。

## 当前进度

- [x] 词法分析（Lua 5.1–5.5 / LuaJIT 扩展符号）
- [x] Lua 语法解析（可恢复错误，红绿树 CST）
- [x] EmmyLua / LuaCats 注解解析
- [x] 语义分析 / 类型推断（单文件：作用域、注解绑定、基础推断、undefined-global）
- [x] 多文件工作区 + `require` 解析
- [x] 内置 `.emmyrc` 默认值（三国 LuaScripts）
- [x] 跨文件 class/全局符号表 + `require` 导出类型
- [x] 补全 / 跳定义 / signature help / hover / `self` 方法
- [x] 模糊子串补全
- [x] LSP stdio（无参数或 `--lsp`：`dotnet run --project src/EmmyLua.Cli`）
- [x] rename / references / semantic tokens / 增量 didChange / 诊断推送
- [x] 流收窄（type()）、赋值/参数类型检查、stdlib 成员
- [x] 按 decl 过滤引用、脏文件 AnalyzeFile
- [x] documentSymbol / inlayHint / codeAction / prepareRename

## 工程

| 项目 | 说明 |
| --- | --- |
| `LuaAnalyzer` | Parser + Analysis + LSP + 入口 |
| `LuaAnalyzerTests` | 全部单元测试 |

```bash
dotnet test
dotnet run --project LuaAnalyzer
dotnet run --project LuaAnalyzer -- --dump-tree path/to/file.lua
```
