# 酷狗封面提取工具

[![Release](https://img.shields.io/github/v/release/YunXiZheng/kugou-cover-tool?color=3B6CF6)](https://github.com/YunXiZheng/kugou-cover-tool/releases)
[![Downloads](https://img.shields.io/github/downloads/YunXiZheng/kugou-cover-tool/total?color=14804A)](https://github.com/YunXiZheng/kugou-cover-tool/releases)
[![Build](https://github.com/YunXiZheng/kugou-cover-tool/actions/workflows/build.yml/badge.svg)](https://github.com/YunXiZheng/kugou-cover-tool/actions/workflows/build.yml)
[![License](https://img.shields.io/github/license/YunXiZheng/kugou-cover-tool)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Android-lightgrey)
![Size](https://img.shields.io/badge/size-exe%2059KB%20%7C%20apk%2045KB-informational)

从酷狗音乐分享链接里抓取歌曲封面，提供 **4096×4096 高清原图** 与 **1000×1000 标准图** 两种尺寸。

- **Windows 桌面版**：单文件 exe，支持一次粘贴多条链接批量提取
- **Android 版**：APK，手机上直接提取并保存到相册
- 图片取自酷狗 CDN 原始 JPEG，不做二次压缩
- 无需登录酷狗账号

> 本项目与酷狗音乐官方无关，仅为个人学习与自用便利。

## 界面

<table>
<tr>
<td align="center" width="55%"><img src="docs/windows-ui.png" alt="Windows 界面"><br><sub>Windows 版：支持一次粘贴多条链接</sub></td>
<td align="center" width="45%"><img src="docs/android-ui.jpg" width="260" alt="Android 界面"><br><sub>Android 版：提取后一键存相册</sub></td>
</tr>
</table>

## 下载

到 [Releases](https://github.com/YunXiZheng/kugou-cover-tool/releases) 页面下载：

| 平台 | 文件 | 说明 |
|---|---|---|
| Windows 10/11 | [kugou-cover.exe](https://github.com/YunXiZheng/kugou-cover-tool/releases/download/v1.0.0/kugou-cover.exe) | 免安装，双击运行 |
| Android 5.0+ | [kugou-cover.apk](https://github.com/YunXiZheng/kugou-cover-tool/releases/download/v1.0.0/kugou-cover.apk) | 自签名，需允许「安装未知来源应用」 |

## 从源码运行

```bash
git clone https://github.com/YunXiZheng/kugou-cover-tool.git
```

编译方法见文末「自行编译」。

## 使用

### Windows

1. 双击 `kugou-cover.exe`（下载后可自由改名，不影响使用）
2. 粘贴酷狗分享链接，**一行一个，可一次粘贴多条**
3. 勾选尺寸（4096 高清 / 1000 标准）
4. 选择保存位置（默认是程序旁的 `输出`）
5. 点「开始提取」或按 `Ctrl+Enter`

结果按「歌手 - 歌名」建文件夹：

```
保存目录\
└─ 歌手 - 歌名\
   ├─ 歌手 - 歌名 4096x4096.jpg
   └─ 歌手 - 歌名 1000x1000.jpg
```

小技巧：整段分享文案（形如 `分享某某的单曲《歌名》: https://... （来自@酷狗音乐）`）可以直接粘，程序会自动识别其中的链接。

### Android

1. 安装 APK（首次需允许未知来源）
2. 粘贴链接，选尺寸，点「提取封面」
3. 预览确认后点「保存到相册」，图片存到 `Pictures/酷狗封面/`

页面底部有「运行日志」，提取失败时可在那里看到 HTTP 状态码与具体异常。

## 获取分享链接

酷狗 App → 歌曲页 → 分享 → 复制链接，得到形如：

```
https://m.kugou.com/share/song.html?chain=xxxxxxxx
```

**链接有时效**，过期后酷狗会返回 `Error` 页面，重新分享一次即可。

## 原理

分享页 HTML 里内嵌了歌曲信息，其中封面字段是带占位符的模板：

```
http://imge.kugou.com/stdmusic/{size}/20250101/20250101191824353274.jpg
```

把 `{size}` 替换成 4096 即可拿到 CDN 允许的最大尺寸。程序做的事：

1. 请求分享页（移动端 UA）
2. 正则取出 `songName` / `author_name` / `album_img`
3. 替换尺寸占位符，下载图片并校验 JPEG 头
4. 按 4096 → 3000 → 2000 逐级降级（老资源可能没有 4096）

## 自行编译与自动构建

本项目发布的两个产物**都由 CI 从同一份源码编译**：推送到 `main` 或打 `v*` 标签时，GitHub Actions 会自动
编译 Windows exe 与 Android apk（见 [.github/workflows/build.yml](.github/workflows/build.yml)），
标签构建还会自动附加到对应的 Release。工作流状态可看 [Actions](https://github.com/YunXiZheng/kugou-cover-tool/actions)。

手动编译见下。

### 关于 APK 签名

GitHub Actions 默认会用**临时密钥**给 APK 签名，这样每次构建的签名都不同，用户无法覆盖升级。
要让它产出可发布的安装包，在仓库 `Settings → Secrets and variables → Actions` 添加：

| Secret | 内容 |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | 你的 keystore 文件 base64 编码（`base64 -w0 release.keystore`） |
| `ANDROID_KEYSTORE_PASS` | keystore 密码 |
| `ANDROID_KEYSTORE_ALIAS` | 密钥别名（可选，默认 `kugou`） |

没配置时工作流照样能跑，只是产物仅适合测试。

仓库不含编译产物，需要时按下面步骤构建。

### Windows 版

需要 Windows 自带的 .NET Framework 4.x（`csc.exe`），无需安装任何 SDK：

```powershell
cd windows
powershell -ExecutionPolicy Bypass -File build.ps1
```

产物在 `dist\酷狗封面.exe`。

### Android 版

需要 JDK 17 与 Android SDK（`platforms;android-34`、`build-tools;34.0.0`）：

```powershell
cd android
# 先按需修改 build.ps1 顶部的 JAVA_HOME / SDK 路径
powershell -ExecutionPolicy Bypass -File build.ps1
```

构建流程不依赖 Gradle：`aapt2` 编译资源 → `javac` → `d8` → `zipalign` → `apksigner` 签名。
仓库内附调试用密钥生成步骤，正式发布请换成你自己的密钥。

## 项目结构

```
kugou-cover-tool/
├─ windows/
│  ├─ src/KugouCoverTool.cs     Windows 版全部逻辑与界面（WinForms）
│  ├─ build.ps1
│  └─ app.ico
├─ android/
│  ├─ src/com/kugou/cover/MainActivity.java
│  ├─ AndroidManifest.xml
│  ├─ res/                      启动图标
│  └─ build.ps1
├─ docs/                        截图
└─ dist/                        本地编译产物（已 gitignore）
```

## 常见问题

**提示「这条分享链接已失效」**
酷狗对过期链接返回标题为 `Error` 的页面。分享链接有时效，重新分享拿新链接。

**保存时提示没有写入权限**
换一个保存目录。某些受系统保护或被安全软件接管的目录会拒绝写入。

**Windows 提示"Windows 已保护你的电脑"**
exe 未做代码签名，SmartScreen 会拦一次。点「更多信息」→「仍要运行」即可。

**APK 装不上**
部分手机管家会拦截自签名应用，需要手动允许；小米/华为可临时关闭"纯净模式"。

**提取到的封面和印象中不一样**
部分歌曲的 `album_img` 关联的是所属专辑封面，而非单曲专属插画，以酷狗页面显示为准。

## 免责声明

本工具仅读取酷狗公开分享页中已内嵌的封面地址，不涉及账号、付费内容或音频文件。
封面版权归原作者及版权方所有，请仅用于个人收藏、歌单美化等合理用途，不要用于商业分发。

## 反馈

遇到问题或想提建议，请到 [Issues](https://github.com/YunXiZheng/kugou-cover-tool/issues/new/choose) 按模板提交，
附上平台、版本、酷狗链接（会过期，请尽快）和日志，能大幅缩短定位时间。

## License

[MIT](LICENSE)
