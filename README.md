# 希沃快传 · SeewoQuickShare

把课件、文档、图片拖进窗口，一键上传到云端并生成分享链接与二维码。

![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)
![Platform](https://img.shields.io/badge/Windows-10%2F11-0078D4)
![License](https://img.shields.io/badge/license-MIT-green)

---

## 它解决什么问题

教室里传课件，常见做法是拷 U 盘、发微信、或者用希沃白板自带的"分享"。前两种麻烦，后一种——**已经失效了**。

本工具从 `SeewoIwbAssistant 0.0.3.1309` 里提取出一条**仍然可用**的上传链路，做成独立的 Windows 小工具：拖进去，出链接，扫码就能下。

## 功能

- **拖拽即用**：文件、整个文件夹直接拖进窗口，递归添加，自动忽略 `~$` 临时文件和 `Thumbs.db`
- **批量上传**：多文件排队上传，逐个显示进度与状态
- **链接 + 二维码**：上传完成自动生成，**点击左侧任意文件可切换查看对应的链接与二维码**，支持复制、打开、保存
- **不限格式**：服务端不校验扩展名，pptx / pdf / 图片 / 压缩包 / 视频都可以
- **无需登录**：走匿名公开接口，不用注册希沃账号

## 下载

前往 [Releases](https://github.com/ZoeRift805/seewo-quickshare/releases) 页面下载。

| 文件 | 说明 |
|---|---|
| `SeewoQuickShare-*-win-x64.exe` | **推荐**。自包含运行时，双击即用 |
| `SeewoQuickShare-*-win-x64-framework-dependent.exe` | 精简版，需已安装 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0) |

## 使用

1. 打开 `SeewoQuickShare.exe`
2. 把要分享的文件拖进窗口，或点「添加文件」「添加文件夹」
3. 点「开始上传并生成分享」
4. 复制链接或保存二维码发给对方

## 能力边界

| 项 | 限制 |
|---|---|
| 单文件大小 | **500 MB**（服务端策略硬限制） |
| 文件格式 | 不限 |
| 链接性质 | 公开直链，无访问控制 |
| 存储位置 | 希沃临时公共桶 `tmp-aliyun-pub` |
| 有效期 | 长期可访问，但官方回收策略未公开 |

> ⚠️ 链接是公开的，任何人拿到即可下载。**请勿上传敏感文件**。重要文件请自行保留原件。

## 与原版希沃分享的区别

原版希沃白板的"分享"是把每一页幻灯片**截图成 JPG** 再上传，分享页是一个 H5 翻页播放器，所以文字不能选、动画和音视频都会丢。而且那条链路（`lizhi.seewo.com`）的服务端接口现已关停，返回 `验证错误/checkkey`。

本工具上传的是**原始文件**，对方下载后得到的是完整原稿。

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```bash
git clone https://github.com/ZoeRift805/seewo-quickshare.git
cd seewo-quickshare
dotnet build src/SeewoShare.csproj -c Release
```

自包含单文件发布：

```bash
dotnet publish src/SeewoShare.csproj -c Release -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -o publish
```

## 技术实现

### 上传链路

```
GET  https://edu.seewo.com/api/v2/upload/attachment/public/policy
       └─ 返回阿里云 OSS 直传凭证（policy / signature / key / callback）
POST https://tmp-aliyun-pub.oss-cn-hangzhou.aliyuncs.com
       └─ multipart 表单 + 文件
       └─ OSS 回调 cstore-cb-simple.seewo.com
       └─ 返回 {"code":0,"data":{"downloadUrl":"..."}}
```

### 两个实现要点

**1. multipart 字段名必须带引号**

OSS 的表单解析极严。.NET 的 `MultipartFormDataContent` 生成的是 `name=xxx`（无引号），会直接返回 `400 MalformedPOSTRequest`。必须手写序列化成 `name="xxx"`，且文件字段放在最后。见 `src/SeewoUploader.cs` 里的 `OssFormContent`。

**2. 二维码零依赖**

`src/QrCodeGenerator.cs` 是自研实现：字节模式、版本 1–10、纠错等级 M、掩码 0，含 GF(256) 运算与 Reed-Solomon 纠错。这样发布时不需要任何第三方包，单文件即可运行。已用 ZXing 交叉验证 4/4 通过（含中文路径与长 URL）。

## 项目结构

```
seewo-quickshare/
├── src/
│   ├── SeewoUploader.cs      上传核心：取策略 + OSS 直传
│   ├── QrCodeGenerator.cs    二维码编码器（零依赖）
│   ├── MainWindow.xaml       界面
│   ├── MainWindow.xaml.cs    交互逻辑
│   ├── App.xaml
│   └── SeewoShare.csproj
└── .github/workflows/
    └── release.yml           打 tag 自动构建并发布 Release
```

## 发布新版本

```bash
git tag v1.0.0
git push origin v1.0.0
```

GitHub Actions 会自动编译、打包两种产物并创建 Release。

## 免责声明

本项目仅供学习与个人使用。所调用的接口属于希沃（Seewo）的客户端内部接口，可能随时变更或关闭。请勿用于商业用途或上传违法违规内容。

## License

[MIT](LICENSE)
