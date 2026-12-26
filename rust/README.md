# E-Tab Rust 0.1.0 核心验证版

仅验证 Windows 11 文件资源管理器窗口合并。Rust 负责 WinEvent 监听、COM 导航、路径校验和窗口恢复。PowerShell 测试脚本在进程退出后通过 MaskRecovery.cs 清理残留透明状态。

## 试用

需要支持标签页的 Windows 11、PowerShell 7、Rust 2024 edition 工具链及 MSVC 构建工具。请使用不含空格、中文或 URL 特殊字符的本地路径。先退出其他 E-Tab 实例，在仓库根目录运行以下命令。

```powershell
cd rust
cargo build --release --locked --manifest-path probe/Cargo.toml --target-dir probe/target
pwsh -NoProfile -File ./demo.ps1
```

保留自动打开的 anchor 标签页。按回车打开一个测试目录，等合并完成再继续。输入 q 正常退出。测试窗口和目录保留供检查。

仅合并 fixtures 下的 case- 测试目录。全局窗口事件可能使其他新开的资源管理器窗口短暂隐藏，测试期间请避免其他文件操作。不要同时强制结束脚本和子进程，否则窗口透明状态可能无法恢复。此版本没有正式版的托盘、设置和自启动功能。

## 本机测试

与 v8.0.0 交替测试六轮，各 18 次。从请求打开目录计时，直到源窗口消失、目标标签页路径正确且不忙。Rust 中位数 656.5 ms，最慢 713 ms。v8.0.0 中位数 616 ms，最慢 806 ms。Rust 的 732 次窗口状态采样未检测到可见源窗口。采样无法排除帧间闪烁，结果仅代表该测试环境。
