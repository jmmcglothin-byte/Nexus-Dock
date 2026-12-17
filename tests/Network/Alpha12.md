# SpectraDock 5.0.0-alpha.12 validation

## Adaptive WAN comparison

The rolling ICMP threshold is the largest of 10 ms, one quarter of the light median and three times the median absolute deviation of recent light intervals. Three elevated intervals must have stable transfer direction and volume. The range of their RTTs must fit within the larger of 8 ms or half the excess median delay. The trial uses the loaded median as its anchor. A shift exceeding the larger of 5 ms or 30% of the excess delay stops a loaded trial. These local heuristics complement the same-flow UDP, authorization and rollback checks. They cannot identify the congested hop.

One Predecessor practice session ran with a 53.2 MB HTTP body transfer over 30 seconds. All 90 ICMP replies returned from 1.1.1.1. Eighteen qualifying game windows included ten light and eight transfer windows.

| Measure | Light | Loaded |
| --- | ---: | ---: |
| ICMP mean | 28.6 ms | 28.8 ms |
| UDP receive-gap variation | 5.4 ms | 5.6 ms |

The session logged elevated ICMP jitter, but no sustained delay. The field command returned 3 as designed, with no policy applied and no recovery journal. There is no game RTT, loss or live congestion benefit estimate. A separate 396-echo loopback exercise used a simulated priority scheduler and simulated probe delay. It measured 62.36 ms baseline variation and 7.20 ms with preferential service. Renewal and rollback passed. See Alpha11.md for field-test safeguards.

## Native SNI module

The WPF control draws at a fixed vector scale inside a Viewbox. No bitmap or GIF is loaded. Twelve ring segments, six peripheral nodes, six spokes, the center, the sweep and six hexagon edges sample 32 positions across the existing SignalRGB edge stream. Smaller frames share positions. These are existing lighting channels, not a separate device. Brush updates do not restart animation clocks. The icon falls back to theme colors when a synchronized stream ends. Custom colors apply when sync is off.

Settings are available in Modules and standalone advanced SNI settings. Existing saved animation and lighting flags are honored. The badge counts pending TCP recommendations and supported adapter suggestions. Discovery indicates endpoint observation, without asserting that a peer is the game server. Dominant UDP peer addresses remain in live diagnostics only. The success ripple represents an observed improvement, not policy installation.

## Checks and overhead

The offscreen WPF fixture used the production XAML module and a separate 42-DIP icon host. It exercised all 11 states, 18 layout combinations, minimum and maximum icon settings, hover on/off, badge, health and state opt-outs, reduced motion input, theme and custom colors, hide/resume, static and dynamic frames, legacy mapping, and simulated disconnect/reconnect. A local protocol 2 frame with 48 edge channels was also replayed through the production decoder. No SignalRGB device was reconfigured or physically disconnected. The initial resume test caught a stationary transform. Targeting the visible element's transform fixed it.

Final offscreen samples ran for 3.2 seconds each on WPF tier 2 with Predecessor running. Storyboards request 24 frames per second. CPU is process time as a percentage of one logical processor. GPU is the sum of process 3D engine counters. Managed heap is sampled after collection. These values include the fixture and do not estimate whole-dock overhead or in-game FPS impact. A zero CPU sample reflects timer granularity.

| Mode | CPU | Million cycles/s | GPU 3D | Managed KiB | Private KiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Static | 0.00% | 17.62 | 0.000% | 5665 | 77004 |
| Radar | 0.96% | 178.36 | 0.503% | 5669 | 67668 |
| Path pulses | 0.97% | 189.00 | 0.461% | 5722 | 69092 |
| Radar with changing RGB | 0.00% | 309.95 | 0.876% | 5672 | 71512 |

The exact Release build passed with zero warnings and errors. All 180 network checks passed. Per-process ETW requires the elevated helper on this machine. Five policy and four adapter mock checks, preset tests, flyout and WPF smoke checks passed. The test-only PNG is a diagnostic render and is never used by the dock.
