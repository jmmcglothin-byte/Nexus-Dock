using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace SpectraDock.NetworkIntelligence;

internal record AdapterSetting(string Key, string Name, string Value, string[] Choices);
internal record PhysicalLink(string Name, string Model, string Provider, string Driver, string Media,
    bool Primary, AdapterSetting[] Properties);
internal record Advice(string Setting, string Current, string Proposed, string Reason, string Confidence,
    string Risk, RestartRequirement Restart)
{
    public override string ToString() => $"{Setting}   {Current} → {Proposed}\n{Reason}\n{Confidence} confidence. {Risk} {Restart} restart required. Review only.";
}
internal record AdapterReview(string Link, string Details, Advice[] Items, string Summary)
{
    public static AdapterReview Evaluate(string audit, Activity activity, double threshold, int samples, int udpSamples = 0)
    {
        var parts = audit.Split("---SNI---", 2);
        if (parts.Length != 2) return new("Unavailable", audit, Array.Empty<Advice>(), "Waiting for physical adapter data.");
        PhysicalLink[] links;
        try { links = JsonSerializer.Deserialize<PhysicalLink[]>(parts[1].Trim()) ?? Array.Empty<PhysicalLink>(); }
        catch (JsonException) { return new("Unavailable",parts[0],Array.Empty<Advice>(),"Adapter data could not be read."); }
        var detail = parts[0].Trim() + "\n" + string.Join("\n",links.Select(c =>
            $"{c.Name}   {c.Model}   {c.Media}   {c.Provider} driver {c.Driver}\n" +
            string.Join("\n",(c.Properties ?? Array.Empty<AdapterSetting>()).Select(p=>$"{p.Name}   {p.Value}"))));
        var link = links.FirstOrDefault(x=>x.Primary);
        if (link == null) return new("No physical default",detail,Array.Empty<Advice>(),
            "No active physical IPv4 default route identified. Adapter advice withheld.");
        var result = new List<Advice>();
        var settings = link.Properties ?? Array.Empty<AdapterSetting>();
        void Suggest(string key, string value, string reason, string risk)
        {
            var prop = settings.FirstOrDefault(p=>p.Key==key);
            if (string.IsNullOrEmpty(prop?.Value) || prop.Value==value || prop.Choices?.Contains(value)!=true) return;
            result.Add(new Advice(link.Name+" / "+prop.Name,prop.Value,value,reason,
                Math.Max(samples,udpSamples)>=3 ? "Moderate" : "Low",risk,RestartRequirement.Adapter));
        }
        if (udpSamples >= 3 && activity.Datagram is { Flow: not null, Variation: >= 12 })
        {
            Suggest("*InterruptModeration", "Disabled",
                "Sustained UDP arrival variation. Compare receive batching after play. Server pacing may also explain the variation.",
                "More interrupts may increase CPU load and frame time.");
        }
        else if (activity.Tcp > 0 && activity.Rtt >= threshold && samples >= 3)
        {
            string reason = $"{activity.App} TCP RTT {activity.Rtt:0.#} ms exceeded the {threshold:0.#} ms review level. ";
            if (activity.Competition != "")
                Suggest("*RSS","Enabled",reason+"Concurrent transfers may benefit from distributing receive work across cores.",
                    "CPU scheduling and throughput may change.");
            else
                Suggest("*InterruptModeration","Disabled",reason+"A controlled comparison could isolate batching delay. The remote path may be responsible.",
                    "More interrupts can increase CPU load and frame time.");
        }
        string summary = settings.Length==0 ? "Driver properties unavailable. No adjustments proposed." :
            result.Count==0 ? "No beneficial adapter change identified from the available evidence." :
            string.Join("\n",result.Select(x=>x.ToString()));
        if(result.Count==0)
        {
            string Explain(string key,string label,string desired)
            {
                var p=settings.FirstOrDefault(x=>x.Key==key);
                string reason=string.IsNullOrWhiteSpace(p?.Value) ? "excluded, driver value unavailable" :
                    p.Value==desired ? "already at review target" :
                    p.Choices?.Contains(desired)!=true ? "excluded, driver does not advertise "+desired :
                    "retain pending controlled "+(key=="*RSS"?"concurrent TCP throughput":"latency and CPU")+" testing";
                return label+" · "+(p?.Value??"unknown")+" · "+reason;
            }
            summary+="\n"+Explain("*RSS","Receive scaling","Enabled")+"\n"+
                Explain("*InterruptModeration","Interrupt moderation","Disabled")+"\n"+
                (samples<3 && udpSamples<3 ? "Insufficient repeated elevated TCP RTT or UDP variation evidence." :
                 "No supported change met all review conditions.")+
                " Other driver properties are inventory only. No validated tuning rule.";
        }
        return new(link.Name,detail,result.ToArray(),summary);
    }
}
