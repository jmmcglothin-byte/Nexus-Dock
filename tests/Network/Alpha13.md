# SpectraDock 5.0.0-alpha.13 validation

## Loaded UDP trials

Short automatic UDP trials under sustained load now check whether an apparent improvement disappears after policy removal. The coach asks for rollback after three qualifying priority intervals, waits for cleanup, skips the transition interval and measures three untreated windows. The flow, incoming rate, background transfers and elevated probe delay must remain comparable. The untreated mean and at least two of three intervals must exceed the priority mean by the required margin. Otherwise the outcome stays inconclusive. The report includes the post-removal mean and count. No second policy is requested. Continuous priority still uses its existing rolling evaluation and renewal behavior.

## Live Predecessor practice

The explicitly approved extended mode allowed up to 180 MB in 60 seconds. Cloudflare returned HTTP 429 after 45 MB in 15.48 seconds. The transfer stopped without retrying. All 135 ICMP replies arrived, and 27 game windows qualified for observation.

| Untreated condition | Windows | Mean probe RTT to 1.1.1.1 | Mean UDP arrival variation |
| --- | ---: | ---: | ---: |
| Light traffic | 22 | 25.7 ms | 4.7 ms |
| Concurrent transfers | 5 | 23.0 ms | 4.0 ms |

No sustained delay qualified. Field exit 3 means insufficient pressure. No Windows policy was applied. Game RTT and packet loss were not measured. The download did not establish a congested WAN comparison. A future field run should use a consented, sustained transfer from a controlled source or naturally occurring load.

## Local validation

Network.exe --udp-withdrawal sent 504 real loopback UDP echoes while simulating the queue, priority scheduling, competing rates and ICMP delay. Mean receive-gap variation under backlog was 62.84 ms before priority, 7.14 ms during it and 64.25 ms after removal. The simulated scheduler favored the test packets by design. This checks the state transitions, not Windows QoS performance. The 188 network checks include persistent improvement without priority, load shifts, interrupted comparisons and a returning backlog.

The existing --wan-practice --elevate command observes existing traffic. The optional --sustained-download switch requests the extended download, while --capped-download retains the original shorter mode. Use only with permission to load the shared link. The --allow-priority flag separately authorizes a temporary UDP policy for all processes named PredecessorClient-Win64-Shipping.exe. Standard-user ETW access was denied here, so the live observation used the approved session helper.
