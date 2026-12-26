#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
[[ $(uname -m) == arm64 ]] || { echo '自动构建当前仅支持 Apple Silicon (arm64)；Intel Mac 需使用 Xcode 手动编译，未纳入本轮验证'; exit 1; }
cache="$HOME/Library/Caches/LinkBridge-build"
tmp=$(mktemp -d /tmp/linkbridge-build.XXXXXXXX)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$cache" "$tmp/Windows" "$tmp/sdk"
fetch(){
 local path="$cache/$1"
 if ! echo "$2  $path" | shasum -a 256 -c - >/dev/null 2>&1; then
  curl -fLsS --retry 3 --connect-timeout 15 "$3" -o "$tmp/$1"
  echo "$2  $tmp/$1" | shasum -a 256 -c -
  mv "$tmp/$1" "$path"
 fi
}
echo '1/3  校验工具链'
fetch alternate.tgz 1cb1221a554e404646fc20943c60511f46be35161395ef8fb4dc21a294d73d36 https://builds.dotnet.microsoft.com/dotnet/Runtime/8.0.22/dotnet-runtime-8.0.22-osx-arm64.tar.gz
fetch compiler.zip fe24ef31a6ffcb7c49383d2fd362763dee291ad9b9d98cc0c19ef80203b99ebc https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/4.12.0/microsoft.net.compilers.toolset.4.12.0.nupkg
fetch refs.zip 8a7e348538e7eb91351696911689f49e3d4f63f8bab517432bbe159b8b1104a2 https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/1.0.3/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg
tar xzf "$cache/alternate.tgz" -C "$tmp/sdk"
unzip -q "$cache/compiler.zip" 'tasks/netcore/bincore/*' -d "$tmp"
unzip -q "$cache/refs.zip" 'build/.NETFramework/v4.8/*' -d "$tmp"
echo '2/3  Windows .NET Framework 4.8'
src=(Windows/{Bridge,Controls,Browser,Folders,Cable,ProductUI,ShortcutManager,UiTokens,ReverseInput,Session,Layout,Settings,Transfers,WebUI,OtiBridge,OtiLink,Deployment}.cs)
wv2=(-r:"$PWD/Windows/lib/Microsoft.Web.WebView2.Core.dll" -r:"$PWD/Windows/lib/Microsoft.Web.WebView2.WinForms.dll")
res=(-resource:"$PWD/Windows/web/index.html",LinkBridge.web.index.html)
compile(){
 "$tmp/sdk/dotnet" "$tmp/tasks/netcore/bincore/csc.dll" -nologo -nostdlib -deterministic -optimize+ -lib:"$tmp/build/.NETFramework/v4.8" -r:mscorlib.dll,System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.Xml.dll "${src[@]}" "$@"
}
compile -target:winexe -win32icon:Windows/LinkBridge.ico "${wv2[@]}" "${res[@]}" -out:"$tmp/Windows/LinkBridge.exe"
cp Windows/lib/*.dll "$tmp/Windows/"
mkdir -p "$tmp/Windows/web"; cp Windows/web/index.html "$tmp/Windows/web/"
compile -main:Test tests/Test.cs "${wv2[@]}" "${res[@]}" -out:"$tmp/Test.exe"
compile -main:ReverseTestMain tests/ReverseInputTest.cs "${wv2[@]}" "${res[@]}" -out:"$tmp/ReverseInputTest.exe"
file "$tmp/Windows/LinkBridge.exe"
runtime="$tmp/sdk/shared/Microsoft.NETCore.App/8.0.22"
"$tmp/sdk/dotnet" "$tmp/tasks/netcore/bincore/csc.dll" -nologo -nostdlib -optimize+ -lib:"$runtime" -r:System.Private.CoreLib.dll,System.Runtime.dll,System.Console.dll,System.Drawing.Primitives.dll,System.Collections.dll,System.Threading.dll -out:"$tmp/core.dll" Windows/ReverseInput.cs Windows/Session.cs tests/ReverseCore.cs
echo '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.22"}}}' > "$tmp/core.runtimeconfig.json"
"$tmp/sdk/dotnet" "$tmp/core.dll" | tee "$tmp/core.log"
(cd "$tmp" && zip -q LinkBridge-Windows-Tests.zip Test.exe ReverseInputTest.exe)
(cd "$tmp/Windows" && zip -qr ../LinkBridge-Windows.zip LinkBridge.exe *.dll web)
[[ ${1:-} != --windows ]] || { mkdir -p dist/windows-only; cp "$tmp/Windows/LinkBridge.exe" "$tmp"/LinkBridge-Windows*.zip dist/windows-only/; exit 0; }
echo '3/3  macOS 构建与离线测试'
LB_OUTPUT="$tmp" bash Mac/build.sh test > "$tmp/mac.log" 2>&1 || { tail -40 "$tmp/mac.log"; exit 1; }
grep -E '^OK |^PASS ' "$tmp/mac.log" || true
ditto -x -k "$tmp/LinkBridge-Mac.zip" "$tmp/verify"
codesign --verify --strict "$tmp/verify/LinkBridge.app"
zip -q "$tmp/LinkBridge-Source.zip" Build.command Build.cmd README.md docs/*.md Windows/LinkBridge.ico "${src[@]}" Windows/lib/*.dll Windows/web/index.html tests/*.cs tools/*.cs tools/Probe.cmd Mac/{Browser.h,Folders.h,ReverseInput.h,Session.h,main.m,shortcuts.m,integration.h,build.sh,probe.c,LinkBridge.png,libusb-1.0.27.tar.bz2}
for z in "$tmp"/LinkBridge-*.zip; do unzip -tq "$z"; done
mkdir -p dist
cp docs/Input-Audit.md "$tmp/Windows/LinkBridge.exe" "$tmp"/LinkBridge-*.zip "$tmp/mac.log" "$tmp/core.log" dist/
(cd dist && shasum -a 256 LinkBridge.exe LinkBridge-*.zip > SHA256SUMS)
echo "完成  $PWD/dist"
