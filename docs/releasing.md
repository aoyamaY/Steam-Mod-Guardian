# Release checklist / 发布检查清单

1. Review the project MIT license and third-party notices; verify redistribution rights and package licenses.
2. Run `build.bat` on an interactive Windows x64 desktop using the .NET 8 SDK. Confirm every fixture and both smoke tests pass; test optional analyzers separately with harmless samples.
3. On a clean Windows VM without .NET, extract the portable ZIP and test the per-user installer, launch and uninstall. Check the application icon, startup, scan, filters, archive warnings and quarantine recovery. CI also runs `./scripts/build-release.ps1 -TestInstaller` to verify silent install and uninstall.
4. Verify the SHA-256 for both `*-portable.zip` and `*-setup.exe`. Inspect the packaged files for secrets, personal paths and build caches. The default build downloads a pinned, hash-verified Inno Setup compiler. Use `-InstallerCompiler` to supply a local compiler.
5. Push source to GitHub and confirm Actions succeeds. Pushing a stable tag matching the application version, such as `v2.1.0`, publishes the ZIP, the installer and both checksum files to GitHub Releases. Authenticode signing is separate.

中文：核对许可证，在 Windows 桌面运行编译脚本和冒烟测试。在未安装 .NET 的干净虚拟机中测试便携包与安装包，检查安装、启动、卸载和两个包的 SHA-256。推送与项目版本一致的稳定标签后，Actions 会自动发布两个包及各自的校验文件。代码签名单独配置。
