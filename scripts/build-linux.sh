#!/bin/sh
# OpenLoop Linux 版发布脚本（WSL2 Ubuntu-22.04）
# 用法：sh ~/olsrc/build-linux.sh（或本脚本在 WSL 内的副本）
# 产物：~/olsrc/run/（OpenLoop 壳 + backends/{OpenLoop.A, OpenLoop.I, wwwroot}）
# 2026-12-06 实测跑通：见 AGENTS.md「WSL2 / Linux 版发布与测评」一节
set -e
export PATH=/root/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
cd ~/olsrc/src/openloop

rm -rf ~/olsrc/dist ~/olsrc/run

# 壳（非 Windows 形态：OpenLoop.Shell）
dotnet publish src/OpenLoop.Shell/OpenLoop.Shell.csproj \
  -r linux-x64 --self-contained true -o ~/olsrc/dist/shell \
  -p:PublishSingleFile=false -p:RestoreIgnoreFailedSources=true

# A/I 发到同一 backends/（各自带依赖与 wwwroot，内容相同）
dotnet publish src/OpenLoop.A/OpenLoop.A.csproj \
  -r linux-x64 --self-contained true -o ~/olsrc/dist/backends \
  -p:PublishSingleFile=false -p:RestoreIgnoreFailedSources=true
dotnet publish src/OpenLoop.I/OpenLoop.I.csproj \
  -r linux-x64 --self-contained true -o ~/olsrc/dist/backends \
  -p:PublishSingleFile=false -p:RestoreIgnoreFailedSources=true

# 组装运行目录（壳在根、A/I 在 backends/）
mkdir -p ~/olsrc/run/backends
cp -r ~/olsrc/dist/shell/. ~/olsrc/run/
cp -r ~/olsrc/dist/backends/. ~/olsrc/run/backends/
chmod +x ~/olsrc/run/OpenLoop ~/olsrc/run/backends/OpenLoop.A ~/olsrc/run/backends/OpenLoop.I

echo "== 发布完成：~/olsrc/run =="
ls ~/olsrc/run/OpenLoop ~/olsrc/run/backends/OpenLoop.A ~/olsrc/run/backends/OpenLoop.I
