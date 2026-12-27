# AutoDL 算力监控

一个用于持续查询 AutoDL 算力市场的 Windows 和 Android 工具。Android 界面适配小米平板 7 的 3:2 屏幕，支持横屏、竖屏与窄幅分屏。

## Android 使用方式

从仓库 Releases 下载签名 APK 并在 Android 8.0 或更高版本设备上安装。

1. 打开应用，点击「登录 AutoDL」，在 AutoDL 官方网页完成手机号或密码登录。
2. 选择 CPU、GPU 或具体型号，需要时输入型号关键词、地区和小时价格上限。
3. 点击「开始监控」，设置 15–600 秒的刷新间隔，并按 Android 提示允许通知。匹配的可租余量将在软件窗口和系统通知中提示。
4. 点击「明细」查看各主机的按量报价，或点击「去租用」直接进入对应主机的 AutoDL 官方页面，核对配置、价格和数量后确认下单。

横屏同时展示监控条件和库存表，竖屏及分屏时自动调整卡片与列表。画面显示 GPU 张数、CPU 平台库存单位以及每个算力单元的小时租用价格。软件会按账号对应的会员等级读取按量价格，并支持最高单价筛选和低价排序。

## 租用环境预选

在 Windows 或 Android 主窗口顶部打开「租用环境」，选择基础镜像、Python / 系统和 CUDA 版本，填写数据盘扩容目标（GB），点击「保存」。登录后会读取 AutoDL 的基础镜像列表。离线时可使用常用选项或按官网显示的名称手动填写。配置保存在当前设备上，重启应用或退出账号后仍可使用。

「恢复默认」会把表单恢复为 Miniconda3、CUDA 11.8、Ubuntu 22.04（优先 Python 3.10）和不扩容，点击「保存」后生效。

「主机明细」显示每台主机的可扩容范围。点击「去租用」时，内嵌页面会按保存的配置选择镜像，再根据该主机实时允许的范围填写扩容大小。填 0 表示不扩容。目标超过上限时按上限预选，下一台主机继续使用原目标。目标低于下限、无法读取范围或缺少指定镜像时，页面会提示手动处理。请核对底部的预选结果与费用后，在 AutoDL 页面确认订单。

## Android 后台监控与提醒

- 开始监控后，Android 前台服务在后台或锁屏时继续轮询。通知栏常驻监控状态，并提供暂停按钮。
- 新出现符合条件的资源或出现更低的匹配报价时，发送包含型号、地区、可用数量和小时单价的系统通知。重复查询到相同余量时不会反复通知。
- 「系统提醒」开关控制可租通知，「后台 / 通知设置」提供系统通知及电池优化设置入口。小米平板上可允许锁屏通知并在应用电池设置中解除后台省电限制。系统可能在深度省电状态下推迟联网查询。
- 点击暂停或退出账号会停止后台轮询。系统回收进程后，如果允许恢复且本机记住的授权仍有效，监控服务可恢复运行。

## 登录与隐私

- 账号、密码和验证码在 AutoDL 官方页面输入，应用通过 AutoDL 登录获得当前会话授权。
- Android 使用 Android Keystore 加密记住的授权，关闭「记住登录」或退出登录可清理本机保存的授权。
- 仓库源码与发布 APK 无预设个人账号、密码、授权令牌、登录缓存或签名私钥。首次安装后请自行登录。
- 应用查询库存与报价，租用确认在 AutoDL 官方页面完成。实际成交价格和库存以官方页面为准。

## Android 构建

需要 JDK 17 或更高版本、Android SDK Platform 35 和 Build Tools 34.0.0。在 Android Studio 中打开 `android/`，或使用仓库中的 Gradle Wrapper。

```powershell
cd android
.\gradlew.bat testDebugUnitTest lintRelease assembleRelease
```

构建得到 `app/build/outputs/apk/release/app-release-unsigned.apk`。发布 APK 可以通过 Android Studio 的签名构建功能或 Android SDK 的 `zipalign` 和 `apksigner` 使用自己的签名密钥生成。更新已安装应用时应使用与原 APK 相同的签名密钥。

## Windows 构建

Windows 版位于 [`desktop/`](desktop/README.md)。首次编译时会自动下载并校验固定版本的 Microsoft WebView2 SDK。

```powershell
cd desktop
.\build.ps1
.\tests\verify.ps1 -Mode core
.\tests\verify.ps1 -Mode rental
```

生成的 `AutoDLMonitor.exe` 需要与 WebView2 DLL 放在同一目录使用。
