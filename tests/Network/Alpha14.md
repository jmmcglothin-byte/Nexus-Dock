# Alpha 14 validation

## Predecessor practice

Run the network test executable with `--wan-practice --elevate --external-load` in practice. Wait for BASELINE READY before starting a normal download on the monitored PC. Only add `--allow-priority` with permission to trial temporary game UDP priority. This mode never starts or stops the external transfer. Traffic on other devices may be invisible to Windows tracing.

The authorized trial returned 3 (insufficient pressure). Of 30 windows, 29 had usable game flows. No measured background direction reached 125 kB/s in those windows. All 150 ICMP probes to 1.1.1.1 returned, averaging 25.7 ms. These measurements describe the probe path only. No policy was applied. Real game benefit, DSCP marking and live withdrawal remain unverified in this run.

After the run, loaded comparisons gained a guard against changes in the dominant flow's send-to-receive ratio over 35% from baseline. This is a comparability heuristic. The ratio does not measure loss. Tests cover changes during priority and after withdrawal.

## Repeatable checks

- Release build passed without warnings. 191 network checks passed. Standard-user ETW access was denied as expected. The practice trial used elevated tracing.
- `--udp-withdrawal` completed 504 loopback echoes. Arrival variation was 62.37 ms before, 7.08 ms during and 62.91 ms after simulated priority. The queue and probe pressure are simulated. This checks the decision and withdrawal sequence only.
- Four adapter and five policy mock checks passed, along with preset tests.
- The WPF harness passed 18 layouts, theme changes, hover on and off, state animations, reduced motion, hide and resume, and replay of a captured local SignalRGB protocol 2 frame with stop and reconnect. The screenshot uses the actual DockWindow in an isolated preview.
- Short WPF process samples with a game running showed 0–0.49% of one CPU core, 0–0.434% GPU 3D and 79–89 MiB private memory across static and animated cases. These are whole harness readings subject to sampling noise, not incremental icon cost.
