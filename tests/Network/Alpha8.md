# SpectraDock 5.0.0-alpha.8 UDP field validation

## Local Windows field result

A dedicated SpectraDockBench.exe sent 80 low-rate A queries for example.com to 1.1.1.1 over UDP port 53 on Ethernet. All 80 returned valid DNS responses. Each phase interleaved eight queries on a socket retained across all five phases with eight on a socket opened for that phase. TShark sampled outbound headers locally with a destination and benchmark source-port filter.

| Phase | Existing socket DNS median (ms) | New socket DNS median (ms) | Local outbound DSCP |
| --- | ---: | ---: | --- |
| Baseline | 34.06 | 31.85 | 0 on 16/16 |
| Priority 1 | 30.98 | 31.55 | 34 on 16/16 |
| Removed 1 | 28.87 | 29.57 | 0 on 16/16 |
| Priority 2 | 37.20 | 34.86 | 34 on 16/16 |
| Removed 2 | 35.13 | 36.53 | 0 on 16/16 |

Both priority cycles passed policy readback, local marking, removal and journal cleanup. The existing socket remained open. The first priority phase was slower than the following untreated phase on both sockets. The second phase was slower than the preceding untreated phase on both sockets. These short observations show no consistent latency advantage. The receiver's DSCP, network queue treatment, performance under congestion and game performance remain unknown. No live game policy was applied.

## Reproduce the benchmark

Use a quiet period when the administrator prompt will not interrupt play. Build tests/Network in Debug. In bin/Debug/net8.0 copy Network.exe to SpectraDockBench.exe alongside the existing managed files. Identify the outbound interface index using the local Wireshark installation's tshark.exe -D. The interface number can change. Run SpectraDockBench.exe --udp-comparison INDEX for the unprivileged baseline only. Append --elevate to request the two temporary priority cycles after the baseline passes. Only run one instance. Exit 0 requires all expected replies and local DSCP values for the requested phases. It does not imply faster performance. An unresolved policy journal prevents a new run.

## Adaptive UDP decisions

The benchmark exercises the policy worker directly. Its DNS times are excluded from application timing history. The production optimizer uses passive arrival variation and the existing authorization and flow quality checks. It waits when the range of three baseline intervals exceeds 25% of their mean. A qualifying comparison must improve by at least the larger of 10% of baseline or the full baseline range. Both the rolling mean and a strict majority of the latest three to five intervals must meet the target.

With local learning enabled, three consecutive insufficient comparable trials within 24 hours pause another attempt. Matching uses the executable and a 20% tolerance for both inbound rate and baseline variation. Incomplete trials, missing rate data and flow changes cannot establish the pause. The decision is a local heuristic. No cloud service is involved. The live DNS comparison does not validate automatic decisions on game traffic.
