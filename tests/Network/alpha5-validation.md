# SpectraDock 5.0.0-alpha.5 field validation

The benchmark confirmed local outbound DSCP marking and automatic rollback. It did not establish an Internet latency benefit or verify how a router treated the packets.

## External samples

Each cell shows the median of six successful requests to 1.1.1.1. Each request used a fresh, locally bound IPv4 socket. TCP measured connection establishment and separately timed completion of TLS for one.one.one.one. UDP measured the response to an example.com A query. All 36 requests completed.

| Measurement | Before | DSCP 34 policy | After removal |
| --- | ---: | ---: | ---: |
| TCP connect | 38.54 ms | 27.00 ms | 27.91 ms |
| TCP including TLS | 87.68 ms | 63.21 ms | 71.49 ms |
| UDP DNS response | 38.29 ms | 39.57 ms | 44.36 ms |
| TCP outbound DSCP | 0 (30 packets) | 34 (30 packets) | 0 (30 packets) |
| UDP outbound DSCP | 0 (6 packets) | 34 (6 packets) | 0 (6 packets) |

TShark sampled the local Ethernet interface in non-promiscuous mode. The filter restricted results to the benchmark source ports, destination IP, protocol and service port. Only DSCP values were output. This observation point cannot confirm markings after physical transmission or at the receiver. Trials ran sequentially, with UDP and TCP policies applied separately. The lower TCP times persisted after removal and UDP times rose. Six samples per phase cannot isolate the effect of priority from normal variation.

## Controlled congestion

A private TCP loopback echo service queued nine local work items ahead of each response. The harness fed measured application echo times including the queue delay into the production Coach. Production monitoring uses Windows TCP statistics. This test does not demonstrate congestion detection on a real game connection or saturation of a shared WAN.

Idle echo measured 23.75 ms. The queued baseline averaged 158.7 ms over three intervals. Coach started a verified TCP trial on SpectraDockBench.exe and excluded the transition sample. Three subsequent intervals averaged 156.2 ms. The observed reduction of about 1.6% fell below the 10% retention threshold. Coach requested rollback. Windows policy cleanup completed, the subsequent TCP headers returned to DSCP 0, and no benchmark process or recovery journal remained. UDP removal was requested by the harness.

## Reproduction

Run only when a Windows elevation prompt is safe. Requires .NET 8, Windows QoS, a working Npcap installation and TShark in the default Wireshark folder. Confirm the outbound adapter number on each machine. The test uses one elevated helper and restricts policy changes to the dedicated benchmark executable. It prints the observed values for review.

```powershell
dotnet build tests/Network -p:AssemblyName=SpectraDockBench -p:EnableSourceControlManagerQueries=false -p:EnableSourceLink=false -o tests/Network/bin/bench
& 'C:\Program Files\Wireshark\dumpcap.exe' -D
$adapter = Read-Host 'Outbound adapter number'
& .\tests\Network\bin\bench\SpectraDockBench.exe --field-test --elevate $adapter
```
