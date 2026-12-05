# 第三方组件与许可证声明（THIRD-PARTY NOTICES）

本文件汇总 **Dlt645Master（DL/T645 电能表调试上位机）** 所使用的第三方组件、其版权归属与许可证。
本程序本身以 **MIT 许可证**发布（见 [LICENSE](LICENSE)），下列组件**各自保留其原有许可证**，不因被本程序引用而改变。

分发本程序的二进制（`Dlt645Master.App.exe`）时，请一并附带本文件与 [LICENSE](LICENSE)。

---

## 1. 运行时依赖（随发布产物分发）

| 组件 | 版本 | 许可证 | 版权人 / 项目 | 用途 |
| --- | --- | --- | --- | --- |
| .NET Runtime / WPF / WindowsDesktop | 8.0 | MIT | .NET Foundation and Contributors — https://github.com/dotnet/runtime | 运行时、WPF 界面框架 |
| System.IO.Ports | 8.0.0 | MIT | .NET Foundation and Contributors — https://github.com/dotnet/runtime | 串口传输（含各平台 native 运行时包） |
| Prism.Core | 9.0.537 | MIT | Prism Library / Brian Lagunas — https://github.com/PrismLibrary/Prism | MVVM 基础（BindableBase、DelegateCommand、事件聚合） |
| Prism.Wpf | 9.0.537 | MIT | Prism Library — https://github.com/PrismLibrary/Prism | WPF 适配（区域、导航、对话框） |
| Prism.DryIoc | 9.0.537 | MIT | Prism Library — https://github.com/PrismLibrary/Prism | Prism 与 DryIoc 集成入口 |
| Prism.Container.Abstractions | 9.0.106 | MIT | Prism Library | 容器抽象（传递依赖） |
| Prism.Container.DryIoc | 9.0.106 | MIT | Prism Library | 容器实现（传递依赖） |
| Prism.Events | 9.0.537 | MIT | Prism Library | 事件聚合器（传递依赖） |
| DryIoc.dll | 5.4.3 | MIT | Maksim Volkau — https://github.com/dadhi/DryIoc | 依赖注入容器（传递依赖） |
| LiveChartsCore | 2.0.4 | MIT | Alberto Rodríguez (beto-rodriguez) — https://github.com/beto-rodriguez/LiveCharts2 | 图表核心（传递依赖） |
| LiveChartsCore.SkiaSharpView | 2.0.4 | MIT | Alberto Rodríguez | SkiaSharp 渲染后端（传递依赖） |
| LiveChartsCore.SkiaSharpView.WPF | 2.0.4 | MIT | Alberto Rodríguez | WPF 图表控件 |
| SkiaSharp | 3.119.0 | MIT | Microsoft / .NET Foundation — https://github.com/mono/SkiaSharp | 2D 图形渲染（传递依赖） |
| SkiaSharp.Views.WPF | 3.119.0 | MIT | Microsoft / .NET Foundation | WPF 承载 SkiaSharp 画布（传递依赖） |
| SkiaSharp.Views.Desktop.Common | 3.119.0 | MIT | Microsoft / .NET Foundation | 桌面视图公共层（传递依赖） |
| SkiaSharp.NativeAssets.Win32 | 3.119.0 | MIT | Microsoft / .NET Foundation | Windows 原生渲染库（传递依赖） |
| SkiaSharp.HarfBuzz | 3.119.0 | MIT | Microsoft / .NET Foundation | 文字整形桥接（传递依赖） |
| HarfBuzzSharp | 8.3.1.1 | MIT | Microsoft / .NET Foundation | 文字整形引擎（传递依赖） |
| HarfBuzzSharp.NativeAssets.Win32 | 8.3.1.1 | MIT | Microsoft / .NET Foundation | 原生整形库（传递依赖） |
| OpenTK | 4.3.0 | MIT | OpenTK Contributors — https://github.com/opentk/opentk | OpenGL 绑定（LiveCharts 的图形宿主，传递依赖） |
| OpenTK.Core / Graphics / Mathematics / Input / Compute / OpenAL | 4.3.0 | MIT | OpenTK Contributors | OpenTK 分模块（传递依赖） |
| OpenTK.GLWpfControl | 4.2.3 | MIT | OpenTK Contributors | WPF 中的 GL 控件（传递依赖） |
| OpenTK.Windowing.* / OpenTK.redist.glfw | 4.3.0 / 3.3.0-pre | MIT | OpenTK Contributors | 窗口与 GLFW 重分发（传递依赖） |
| Microsoft.Xaml.Behaviors.Wpf | 1.1.122 | MIT | Microsoft — https://github.com/microsoft/XamlBehaviorsWpf | XAML 交互行为（传递依赖） |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.1 | MIT | .NET Foundation | DI 抽象（传递依赖） |
| Microsoft.NET.ILLink.Tasks | 8.0.34 | MIT | .NET Foundation | 单文件发布裁剪（构建期，传递依赖） |

## 2. 仅测试期依赖（**不进入**发布产物）

| 组件 | 版本 | 许可证 | 版权人 / 项目 | 用途 |
| --- | --- | --- | --- | --- |
| xUnit / xunit.core / xunit.assert | 2.5.3 | Apache-2.0 | .NET Foundation — https://github.com/xunit/xunit | 单元测试框架 |
| xunit.runner.visualstudio | 2.5.3 | Apache-2.0 | .NET Foundation | 测试运行器 |
| FluentAssertions | 7.2.2 | Apache-2.0 | Dennis Doomen — https://github.com/fluentassertions/fluentassertions | 断言库 |
| Microsoft.NET.Test.Sdk | 17.8.0 | MIT | Microsoft — https://github.com/microsoft/vstest | 测试宿主 |
| coverlet.collector | 6.0.0 | MIT | Coverlet — https://github.com/coverlet-coverage/coverlet | 覆盖率收集 |

> **版本锁定说明**：FluentAssertions 自 8.0 起改为 Xceed 非商业社区许可证，因此本项目锁定 7.2.2（最后一个 Apache-2.0 版本）。LiveCharts2 锁定 2.0.4（首个正式版），以保证构建可重现。

## 3. 许可证条文

- **MIT License**（适用于上表绝大多数组件）：允许使用、复制、修改、合并、发布、分发、再许可与销售，**须在副本中保留版权声明与许可声明**，软件按「原样」提供、不含担保。全文参见 https://opensource.org/license/mit
- **Apache License 2.0**（xUnit、FluentAssertions）：允许商用与修改，须保留版权与许可声明、附上 NOTICE（若有）、并说明修改过的文件；含专利授权条款。全文参见 https://www.apache.org/licenses/LICENSE-2.0
- 本项目的 MIT 许可证与上述许可证**无冲突**：MIT 与 Apache-2.0 均为宽松许可，可被 MIT 项目引用与分发。

## 4. 未使用 / 未引用的内容说明

为避免误解，明确以下事项：

- 本仓库**不包含** DL/T645-2007 标准文本。数据项与帧格式的实现依据公开的协议约定整理，标准原文版权归发布机构，请通过正规渠道获取。
- 本仓库**不包含**任何第三方界面素材、图标库或商业字体。界面图标（`src/Dlt645Master.App/Assets/app.ico`）为本项目自制；界面使用系统自带字体（Microsoft YaHei UI / Segoe UI）。
- 未使用任何需要商业授权的组件（如商业图表库、商业 UI 控件套件）。

## 5. 商标声明

- Windows、.NET、Visual Studio 是 Microsoft Corporation 的商标或注册商标。
- 其他未列明名称可能是其各自所有者的商标。本项目与上述公司无隶属或背书关系。
- `DL/T645` 是中国电力行业标准编号，用于说明协议兼容性，不表示与标准发布机构的任何关联。

---

如认为本清单遗漏或标注有误，请提交 Issue 指正，我们会核对依赖树后更新。
