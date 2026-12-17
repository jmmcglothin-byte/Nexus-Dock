# SpectraDock 5.0.0-alpha.10 field report

## Predecessor practice

The game process retained PID 9848. The elevated helper observed the dominant bidirectional flow using Windows ETW. The separate test harness checked that only the game owned its local IPv4 UDP port before and after each capture. TShark filtered on that source port, the remote IPv4 address and destination port on Ethernet. Each three-second capture used a 42-byte snapshot limit and emitted DSCP values only. No peer identifiers or packet files were saved by the harness.

| Phase | Local outbound DSCP | Receive gap variation, ms |
| --- | --- | --- |
| Baseline | 0 on 237/237 | 5.30, 7.82, 3.51 |
| Temporary game priority | 34 on 232/232 | 5.18, 7.82 |
| Removed | 0 on 231/231 | Not collected after the stop |

The capture intervals and timing windows were separate. The verification transition window (9.58 ms) was excluded. Mean variation rose from 5.54 ms to 6.50 ms. The second priority interval exceeded 125% of baseline, so the guard stopped the test with code 6. The elevated worker verified removal, the recovery journal was absent, and the original game process remained running. All 700 captured headers matched their expected phase. The game trial used a separate, explicitly authorized policy. Automatic mode withheld priority on replay.

The local markings establish neither downstream DSCP preservation nor faster gameplay. Background traffic was light. This was a short, incomplete performance comparison. No RTT, loss, game-server behavior or causal effect can be inferred.

## Adaptive comparison

With qualifying timing data, the optimizer keeps a median of up to nine untreated light-load windows from the same flow in the last two minutes. It needs at least three samples and clears the reference on missing flow, peer changes or pacing shifts above 20%. When a reference exists, loaded arrival variation must exceed the median by at least the larger of 2 ms or 25% of that median before a trial. Other authorization, stability and history gates remain in effect.

For each busy direction, the larger background rate must be at most 1.25 times the smaller rate relative to the baseline anchor. Otherwise a new baseline is required, or an active trial is rolled back as inconclusive. Aggregate traffic is a contention signal. The engine cannot establish actual link saturation from these counters.

The loopback test exchanged 288 UDP echoes. A simulated scheduler reduced variation from 64.35 ms to 7.14 ms under controlled backlog. The optimizer renewed once and rolled back when the simulated load ended. This exercise validates decisions independently of the Windows policy and does not measure real WAN performance.

## Reproduction

Build tests/Network in Debug. Run Network.exe --udp-queue for the loopback exercise. The optional --practice-dscp INDEX --elevate mode requires explicit permission for an administrator prompt and temporary game priority. Use the current Ethernet interface number from tshark.exe -D. The harness supports one running PredecessorClient-Win64-Shipping instance and an IPv4 game flow. It requires ten or more uniformly marked samples per phase and a zero baseline. The 60-second policy covers all matching executables. Avoid starting another instance during the trial.

Codes 2–4 indicate a missing baseline or failed start, 5–7 indicate timing or load interruptions including regression, and 8–10 indicate unsuccessful baseline, priority or restoration header checks. Read the marking and cleanup results separately from the performance outcome.
