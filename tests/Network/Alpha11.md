# SpectraDock 5.0.0-alpha.11 field report

## Predecessor practice with live WAN traffic

One authorized helper observed the running game through Windows ETW. A bounded Cloudflare download transferred 56,050,000 HTTP body bytes in 30 seconds. The app sent five ICMP probes to 1.1.1.1 per interval. All 90 replies arrived. No game endpoint was probed. The 18 four-second windows each had a qualifying UDP flow.

| Untreated windows | Count | Mean ICMP RTT | Mean game UDP arrival variation |
| --- | ---: | ---: | ---: |
| Light traffic before and after | 10 | 34.9 ms | 5.1 ms |
| Concurrent transfers | 8 | 38.1 ms | 4.6 ms |

The three initial light windows yielded a 33 ms probe median. Under load, interval means were 32.8, 35.8, 29.2, 29.8, 45.0, 44.0, 41.6 and 46.2 ms. Only two successive windows reached the 43 ms threshold. Peak UDP arrival variation during transfer was 6.60 ms, below the 12 ms review level. Delay also fluctuated after download completion. Neither sustained congestion nor degraded gameplay was demonstrated.

The field harness returned 3 for insufficient sustained delay. It made no adjustment. The final policy state was idle and the test journal absent. There is no treated comparison or evidence of QoS benefit here. ICMP measures a different destination, and game packet spacing can change with server pacing. Neither is game RTT or packet loss.

## Adaptive behavior

During competing transfers the optimizer now requires a recent same-flow light reference, three consistent UDP windows with elevated variation, and three complete probe windows at least 10 ms and 25% above the median light RTT. Missing, repeated, stale or partial samples interrupt the sequence. Changes in the target, flow, pacing or transfer rate invalidate the comparison. During a loaded trial the optimizer requests rollback on lost pressure or a probe shift exceeding the larger of 10 ms and 25% of the trial anchor. ICMP alone cannot authorize priority. The rolling light reference uses up to nine samples from the last two minutes.

Session reports distinguish untreated transfer and light windows. These descriptive means are separate from the rolling decision baseline. No endpoint is stored by the comparison tracker.

## Validation

The Network suite includes the observed delay, variation and background download sequence, safety limits and synthetic regression tests. The controlled loopback queue sent 396 UDP echoes with simulated background rates, scheduling and ICMP delay. Variation under the simulated backlog averaged 62.35 ms and fell to 7.07 ms with simulated priority. The engine renewed once and rolled back when the backlog cleared. This validates decisions only.

Build tests/Network in Debug. Run Network.exe --udp-queue for the local queue exercise. The optional --wan-practice --elevate mode needs one Predecessor practice client and administrator consent. It observes existing traffic and sends ICMP probes. Only add --allow-priority with explicit approval for a temporary application-wide UDP policy. Only add --capped-download with separate permission for WAN load. The latter requests at most 60 bodies of 950,000 bytes over at most 30 seconds and cancels on a missing probe, a spike of 50 ms over baseline, absolute latency of 150 ms, changed flow or UDP variation above 35 ms. No adapter changes or automatic renewals are used by the field test.
