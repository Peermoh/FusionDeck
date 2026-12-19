# Changes

## 1.4.0 · FusionDeck version series

- Choose Everyday, Gaming or Expert. Each dashboard keeps its own widget order and shortcuts. Switching views leaves power and cooling settings unchanged.
- Gaming adds optional live FPS and frame timing. Expert adds sensor charts and expanded diagnostics.
- Added icon navigation, appearance controls, Windows power mode fallback, separate CPU and GPU restores, traffic history and two-second live timelines.
- See [the detailed changelog](PCOptimizer/README.md) for earlier changes in the 1.x series.

## 2.49.1

- PC Optimizer is now FusionDeck, with a new Windows icon and familiar data locations.
- The dashboard shows CPU and memory trends and adapts to smaller windows.
- Performance includes additional graphics, recording and background controls. Live traffic keeps the selected process during gaps. Interrupted CPU tests no longer replace comparison baselines.

## 2.48.0

- Live traffic follows the selected process by default. Top 8 compares active processes.
- CPU tests now offer gradual or immediate load and separate comparisons by mode.
- Added in-app performance shortcuts and icons for sections and expandable groups.

## 2.47.4

Automatic duplicate scans release file handles before checkpoints. They resume at the saved offset when the file length and UTC modification time match. A changed or missing file is skipped. Manual scans keep their original read behaviour.

## 2.47.3

Automatic review pauses on activity or loss of AC power and preserves in-memory progress while the app remains open.

## 2.47.2

The weekly timestamp advances only when both automatic scans succeed.

## 2.47.1

Improved second-launch handling, made weekly review opt-in for new settings, added upload policy cleanup and extended Reset to cover tweaks, app profiles and bandwidth limits.

## 2.47.0

Added a separate .NET networking library for optional per-app TCP download limits.
