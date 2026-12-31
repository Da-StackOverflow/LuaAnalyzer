# Lua Analyzer (.NET)

从 [emmylua-analyzer-rust](https://github.com/EmmyLuaLs/emmylua-analyzer-rust) 按语义重写的 C# 版本。
拓展 .proto文件着色、跳转

## 工程

| 项目 | 说明 |
| --- | --- |
| `LuaAnalyzer` | Parser + Analysis + LSP + 入口 |
| `LuaAnalyzerTests` | 全部单元测试 |
| `VSCode LuaAnalyzer` | VSCode插件前端 |

安装说明  双击 VSCode LuaAnalyzer/Publish.bat 一键打包安装