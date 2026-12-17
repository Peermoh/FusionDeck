# Contributing

Start with the [build steps](README.md#build-from-source). For a bug report, include the version from Settings → About, Windows build, display scaling and exact steps. Use test files to reproduce cleanup issues. For laptop controls, include the model family and whether the control was disabled.

Keep pull requests focused. Describe the previous behaviour, the change and how to verify it. Include a screenshot with sample data for UI changes. Test at 100% and 150% scaling where possible. Run the Release build with warnings treated as errors.

Preserve confirmation before destructive changes, file rechecks before recycling and the separation between Reset and vault, recovery, email and app-lock data. Do not submit personal logs, certificates, passwords, recovery keys, local settings or build output. For sensitive reports, follow [Security](SECURITY.md).
