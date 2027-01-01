# 拾简工具箱

让日常琐事简单一点。Windows 本地桌面工具箱，每天整理发布一项实用功能。

**发布进度：30 / 48** · 当前版本 `v0.30.0`

[下载最新 Windows 程序](https://github.com/kevinducn-creator/shijian-toolbox/releases/latest)

## 已开放的功能

- [图片瘦身](<docs/图片瘦身.md>)
- [长图与拼版](<docs/长图与拼版.md>)
- [截图遮挡与水印](<docs/截图遮挡与水印.md>)
- [截图提字](<docs/截图提字.md>)
- [音视频剪转](<docs/音视频剪转.md>)
- [PDF 排页与合并](<docs/PDF 排页与合并.md>)
- [照片成册 PDF](<docs/照片成册 PDF.md>)
- [PDF 转图片](<docs/PDF 转图片.md>)
- [资料找句](<docs/资料找句.md>)
- [批量命名](<docs/批量命名.md>)
- [重复文件](<docs/重复文件.md>)
- [文件夹核对](<docs/文件夹核对.md>)
- [大文件分卷](<docs/大文件分卷.md>)
- [常用短语](<docs/常用短语.md>)
- [文本清理](<docs/文本清理.md>)
- [版本对照](<docs/版本对照.md>)
- [专注计时](<docs/专注计时.md>)
- [二维码互传](<docs/二维码互传.md>)
- [多人分账](<docs/多人分账.md>)
- [到期清单](<docs/到期清单.md>)
- [纸张拍照扶正](<docs/纸张拍照扶正.md>)
- [出发与返程清单](<docs/出发与返程清单.md>)
- [工作流水与周报](<docs/工作流水与周报.md>)
- [图片改动对照](<docs/图片改动对照.md>)
- [资料交接包](<docs/资料交接包.md>)
- [随手写草稿](<docs/随手写草稿.md>)
- [聊天文字脱敏](<docs/聊天文字脱敏.md>)
- [照片日期归档](<docs/照片日期归档.md>)
- [字幕校时](<docs/字幕校时.md>)
- [文字分享卡](<docs/文字分享卡.md>)

## 使用

从 Releases 下载 `shijian-toolbox.exe`，在 Windows 10/11 上双击运行。按 Ctrl + K 搜索已开放的功能。

## 从源码构建

在 Windows PowerShell 中运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File src/build.ps1
```

需要 Windows 的 .NET Framework 4.x 编译器和 Windows 元数据组件；第三方依赖及许可位于 `src/vendor`。

## 关于每日发布

这是一套已经写好的 48 项工具的整理发布计划，并非声称每天从零开发。共用基础和功能实现源码先行公开，每日新增一项菜单入口、使用文档和可下载版本。尚未发布的功能不出现在当前程序菜单中。

原始测试针对完整 48 项版本；当前阶段的完整目录断言不适用，发布时另行核验当前目录和新增功能。记录见 [更新日志](CHANGELOG.md)。
