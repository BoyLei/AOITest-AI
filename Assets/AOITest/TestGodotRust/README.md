# godot-networking-poc（证据，不注册下拉）
[固定 Rust 源码 1e2607e](https://github.com/Operatorr/godot-networking-poc/blob/1e2607e79742ba09fe50bcb010a81521458ea6bb/rust/server/src/net/broadcast.rs)；仓库声明 MIT。按服务器 peer 共享网格过滤，以较大退出半径粗筛，再根据上一帧可见集做 1000/1100 距离滞回及带宽调度。无客户端摄像机朝向输入，不是可直接编译的 Unity AOI。
本轮只核对固定 Rust 源码和 Cargo.toml；云端 Git 克隆 503，且缺 Cargo/rustc，Godot Editor 不能替代服务器工具链。没有真实 Unity 集成、原生运行或性能数据。未复制第三方源码；没有下拉项。
