# SpectraDock 5.0.0-alpha.9 field report

## Predecessor practice trial

One explicitly authorized application-scoped UDP DSCP 34 policy was tested against PredecessorClient-Win64-Shipping.exe. Windows verified the temporary policy. The observer read kernel event metadata, did not send probes, and did not reset sockets or change adapters. No game packets were captured for DSCP inspection.

| Four-second windows | Inbound rate per second | Arrival variation in ms |
| --- | --- | --- |
| Matched baseline | 31.4, 29.9, 30.2 | 7.76, 4.47, 5.52 |
| Transition, excluded | 30.3 | 5.53 |
| Priority | 30.0, 31.1, 32.6 | 5.96, 6.50, 9.74 |

A short increase in other downloads to 141.3 kB/s reset the initial baseline. The matched baseline and priority phases had light background traffic. Mean arrival variation went from 5.92 to 7.40 ms. The final 9.74 ms interval crossed the 25% regression guard. The harness stopped, returned code 6 and skipped the post-removal measurements. The elevated worker checked policy absence, the journal was gone and the same game PID remained running. An independent unelevated ActiveStore check was denied.

There is no evidence of a benefit. One short trial cannot attribute the change to QoS. The metric measures variation between consecutive receive gaps and cannot establish game RTT, packet loss, queue depth or downstream treatment. Automatic mode would have withheld this trial because variation stayed below 12 ms. The field harness explicitly requests a single comparison independent of that threshold.

## Adaptive decisions

The selected process is excluded from aggregate background TCP and UDP byte counts. The host-wide signal includes other interfaces and local traffic. A direction at or above 125 kB/s indicates a competing transfer, without proving saturation. A direction change or more than twofold change in an elevated direction invalidates the comparison. Under load, the minimum required improvement rises from 10% to 15%, still subject to the baseline spread and majority checks. Retry history is separated by load category. Legacy records with unknown load cannot suppress new trials.

## Local controlled queue

The --udp-queue test sent 288 UDP echoes on loopback. A simulated service backlog delayed alternating replies. A test policy served them first, then the backlog was removed. Mean variation went from 66.00 to 7.00 ms. The production decision engine requested one renewal and stopped the trial when the load changed. Scheduling affects the exact numbers. The background rate and queue priority are simulated. No live Windows QoS or WAN load was involved in this test.

## Reproduction

Build tests/Network in Debug and run its Network.exe with --udp-queue for the local exercise. The separate --practice-qos --elevate invocation requires explicit permission, a single running Predecessor client in practice mode and an administrator prompt. It affects all matching executable instances while active. It never renews priority. If a recovery journal exists in the test output's practice directory, investigate the outstanding policy before another run. Do not delete the journal to bypass recovery.
