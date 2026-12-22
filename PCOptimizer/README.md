# FusionDeck 1.4.50 feature guide

[Build and run](../README.md#build-from-source) · [Current changes](../CHANGELOG.md)

## Review PC health

Open Home and choose Everyday, Gaming or Expert. Review highlighted findings and expand **What was checked** to see the scope of the scan. Use **Not now** for a seven-day reminder. Use **Show** to revisit hidden items.

## Clean selected files

Open **Maintenance → Junk Cleaner** and scan. Expand a category, inspect the folder and modification time, then select the files you want to remove. Check the selected total before confirming. Use sample files when testing cleanup.

## Check laptop controls

Open **Cooling → Live Sensors** to compare CPU and GPU readings. A missing sensor value does not establish a hardware fault. Use **Hardware → Firmware** to check which controls the device reports. Avoid running multiple tuning utilities at once.

## Investigate a connection

Open **Network → Wi-Fi doctor** for signal and connection checks. Windows may require location access to supply wireless readings. Use **Live Traffic** for per-app activity and **Live Connections** for destinations. Review firewall changes carefully because rules can persist after exit.

## Project structure

The Windows application lives in this directory. The network component is in [PCOptimizer.Network](../PCOptimizer.Network). The internal project names are retained for compatibility. See [third-party notices](THIRD-PARTY-NOTICES.md) for bundled components.
