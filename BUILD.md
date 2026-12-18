# 钉钉待办便签 1.4.0 便携版源码

使用 C#、WPF 和 .NET 8。Windows x64 上安装可构建 net8.0-windows 的 .NET SDK，在项目目录运行以下命令。

```powershell
dotnet publish DingNoteDesk.csproj -c Release -r win-x64 --self-contained true -o publish
```

下载钉钉 Workspace CLI [v1.0.66](https://github.com/DingTalk-Real-AI/dingtalk-workspace-cli/releases/tag/v1.0.66) 的 dws-windows-amd64.zip，检查发布校验值。把原版 dws.exe 放在 publish/tools 下。Sync.cs 会校验该版本 dws.exe 的 SHA-256。分发时保留 DWS 的 LICENSE、NOTICE 和运行组件许可文件。

## 工作方式

- Note.xaml 与 Note.xaml.cs 实现置顶、账号选择、当前页签刷新、详情和提交确认。便签不接收钉钉密码，登录由官方 CLI 发起。
- AccountLogin.cs 通过 DWS 的 auth login --no-browser 获取官方授权入口，仅允许钉钉 HTTPS 页面和本次 DWS 返回的本机回调路径。授权由官方 CLI 完成，账号与组织核对后关联该次 WebView2 用户目录。便签不导出浏览器 Cookie。
- Sync.cs 以当前使用者确认的组织和账号调用 DWS。按当前账号的执行人角色分页，以执行人列表确定完成状态。操作依据任务 ID，更新前检查当前状态，写入后读回确认。
- Pictures.cs 仅在打开详情后按需读取图片，对预览域名、格式和尺寸做检查。WebPictures.cs 使用独立的 WebView2 资料目录，由用户完成网页版钉钉登录。仅接收来自校验后图片地址的响应。Tray.cs 提供托盘驻留。PictureCache.cs 可选用 Windows DPAPI 缓存已加载的预览，按账号、待办和图片地址区分。分发时一并保留 WebView2 的 LICENSE.txt 和 NOTICE.txt。
- 程序同步当前组织内我执行的待办，未接入聊天里的「稍后处理」。登录、权限和服务状态受钉钉与所在组织管理。
- 若要切换 DWS 版本，先重新核对参数、身份映射、响应结构和二进制摘要。

## 发布新版

在 main 上将项目 Version 和 release.version 一起改为相同的新版本号，更新 RELEASE.md，推送后 GitHub Actions 会构建、核对压缩包内容并发布对应标签。普通源码修改不会触发发布。发布失败可核对 Actions 日志，修复后从 main 手动运行 Publish Windows portable release。已存在的版本不会覆盖。

### 本地构建与手动发布

1. 修改项目文件中的 Version，更新说明并提交源码。检查推送到 main 的内容只包含便携版项目、说明和第三方许可。
2. 在 Windows 的 PowerShell 7 中运行 `./package.ps1 -DwsExe 'D:\DWS\dws.exe'`，传入已解压的官方程序路径。脚本校验 DWS，构建程序，在 dist 下新建独立目录并输出 ZIP 和 SHA256SUMS.txt。
3. 用独立的测试目录解压并核对启动、待办详情、图片和托盘。不要将测试目录再次压缩分发。
4. 在 GitHub Releases 创建对应版本的标签，如 v1.4.1，指定已核对的 main 提交，上传脚本生成的 DingNoteDesk-win-x64.zip 和 SHA256SUMS.txt，填写变更说明并发布为最新版。保持文件名不变，README 和便签内的更新链接即可复用。

