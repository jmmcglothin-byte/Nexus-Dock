# SpectraDock 5.0.0-alpha.7 validation

## Observe a game without enabling optimization

Build the Network test project in Debug. Run the following from the checkout in a terminal that already has permission to start an ETW session. Replace the example with the exact game process name. Start the terminal before playing to avoid a focus change from elevation.

```powershell
dotnet build tests/Network -p:EnableSourceControlManagerQueries=false -p:EnableSourceLink=false
tests/Network/bin/Debug/net8.0/Network.exe --observe-game PredecessorClient-Win64-Shipping.exe
```

Alternatively, append --elevate to the executable command from a standard terminal to request the tracing helper before play. The 40-second test observes one matching PID. It prints bound socket counts, dominant flow receive rate and mean absolute change between consecutive receive gaps. Exit 2 means missing or ambiguous target, 3 means game exit, 4 means insufficient usable windows. Success requires three consecutive windows on one flow. It does not apply policies, start a game, send probes or log peer addresses. A successful observation alone cannot establish a benefit.

## Alpha 7 field result

PredecessorClient-Win64-Shipping.exe was observed for 40 seconds with one elevated tracing helper, no priority and no adapter change. The first two windows lacked sufficient traffic. Eight consecutive windows qualified on one flow. In the first three, receive rates ranged from 13.1 to 14.4/s and arrival variation from 18.2 to 18.8 ms. The rate then shifted to 34.7/s and settled around 30/s with 3.5–6.3 ms variation in the last four windows. The game phase was unknown. The untreated change illustrates why a rate transition invalidates a priority comparison. The regression test replays these aggregate windows with a simulated policy and checks cancellation without renewal.

## Evaluate priority

In Advanced, select the game, enable app UDP events and Auto-Tune, choose Autonomous, authorize its executable and explicitly opt into UDP priority. Start the helper before play if required. Approval covers all instances with that name. Keep other copies closed. Observe a comparable match first with Auto-Tune off. Compare reports from the same region and game mode, including an untreated repeat. Record game-provided latency, loss and frame time separately if available.

A qualifying flow carries at least 80% of the PID's inbound datagrams with at least 30 receives and five sends. Three comparable windows at or above 12 ms arrival variation can request DSCP 34. The first verified window is discarded. A trial needs at least 10% lower variation over three windows to qualify for optional renewal. A rate shift above 25%, flow change, missing timing, policy verification loss or regression stops evaluation. The 60-second lease is independent of game sockets. This is a heuristic. Server tick pacing, ETW delivery and changing match conditions can affect the comparison. Windows policy readback cannot establish on-wire marking or game RTT.

## Offline adapter maintenance

The separate [maintenance script](../../src/SpectraDock/NetworkIntelligence/AdapterMaintenance.ps1) defaults to inspection. It is never launched by the dock. Use Get-NetAdapter -Physical to identify the exact InterfaceGuid. Inspect with -InterfaceGuid and -Setting InterruptModeration or RSS. If a driver exposes the supported choices, the candidates are Disabled for interrupt moderation and Enabled for RSS.

Only during planned maintenance after closing games, with the physical adapter already disconnected, an administrator may use -Action Stage. The script confirms the change, saves the original under LocalAppData/SpectraDock/AdapterRecovery, requests NoRestart and verifies the staged value. Activation may require an adapter restart. After any interrupted attempt, inspect PendingRestore. Use -Action Restore with the same GUID and setting while disconnected before starting another trial. A driver change or conflicting value requires manual review. An interrupted process cannot automatically restore a disconnected adapter. Never perform this test over a remote session using the target adapter.
