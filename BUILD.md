# 从源码构建与测试

所有命令均在仓库根目录执行。构建需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。程序的运行环境是 Windows 10 或 11、.NET Framework 4.7.2 或更高版本，以及 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。

## 构建 Windows 程序

在 PowerShell 或 Linux 终端中运行以下命令。首次构建会通过 NuGet 获取 .NET Framework 4.7.2 引用程序集和 Microsoft.Web.WebView2 1.0.2903.40。

```sh
dotnet build src/FitToCoros.csproj -c Release
```

输出在 `src/bin/Release/net472/`。将目录整体复制到 Windows 电脑，保留所有 DLL、`runtimes`、`LICENSE` 和 `third_party`，双击 `FitToCoros.exe`。修改 `src/actions.js` 后需要重新构建，脚本会嵌入可执行文件。

## 运行 C# 离线测试

测试使用临时文件和模拟的 WebView2。第一组检查目录扫描、去重、重启恢复和响应解析。第二组模拟登录失效、上传中断、服务端拒绝和导入结果回传。通过时会输出两行 `PASS`。

在 Windows PowerShell 中运行以下命令。

```powershell
dotnet build tests/Offline.csproj -c Release
.\tests\bin\Release\net472\Offline.exe
```

在 Linux 上安装 Mono 开发工具及 4.7.2 引用程序集，例如 Debian 的 `mono-devel`。可直接编译测试源码，无需下载 WebView2 或安装 .NET SDK。

```sh
mkdir -p tests/bin/mono
mcs -sdk:4.7.2 -langversion:7 -r:System.Web.Extensions \
    -resource:src/actions.js,actions.js -main:Offline \
    -out:tests/bin/mono/Offline.exe \
    src/Storage.cs src/Protocol.cs src/Hub.cs tests/*.cs
mono tests/bin/mono/Offline.exe
```

如果 Linux 主机也安装了 .NET SDK，可以用上面的 `dotnet build tests/Offline.csproj -c Release` 编译，再运行 `mono tests/bin/Release/net472/Offline.exe`。

## 可选的浏览器测试

在 Python 3 虚拟环境中执行以下命令。已有 Chromium 时，可设置环境变量 `CHROMIUM` 指向浏览器可执行文件，并跳过第二行。

```sh
python -m pip install playwright
python -m playwright install chromium
python tests/browser.py
```

测试拦截浏览器请求，使用本地模拟页面和合成数据检查文件选择、提交条件、上传进度及域名限制。以上测试均不需要 COROS 账号。真实登录和导入需要在 Windows 上按照[快速开始](README.md#快速开始)另行验证。
