using System;
using System.Globalization;
using WorldSpatial.V1.Deadline;

namespace A23R0Independent;

/// <summary>A23 R0 独立测试入口：固定输入双 provider 正控、On/Off 同脚本对照、A24/A21 公开入口与测试侧负控。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string fault = null;
        string outDir = "";
        bool listFaults = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--fault" && i + 1 < args.Length)
            {
                fault = args[++i];
            }
            else if (args[i] == "--out-dir" && i + 1 < args.Length)
            {
                outDir = args[++i];
            }
            else if (args[i] == "--list-faults")
            {
                listFaults = true;
            }
            else
            {
                Console.Error.WriteLine("unknown argument: " + args[i]);
                return 2;
            }
        }
        if (listFaults)
        {
            for (int i = 0; i < Negative.Names.Length; i++)
            {
                Console.WriteLine(Negative.Names[i] + " -> " + Negative.ExpectedLabel(Negative.Names[i]));
            }
            return 0;
        }
        if (fault != null)
        {
            return Negative.Run(fault);
        }

        Check.ConfigureOutput(outDir);
        Check.Note("A23 R0 independent test window=" + Fixture.WindowId + " product=" + Fixture.ProductSha + " baseline=" + Fixture.BaselineSha);
        Check.Note("FIXED_INPUT cellWidth=8 margin=0.25 ticksPerSecond=1000 predictionLimit=200 visible=200 preload=300 external=500 plan=v5 GuaranteedLinear validUntil=5000 rev=1 shape=Box1 positions=7.0+t*0.005->7.5->18.0 clock=FakeClock explicitTickOnly");
        DeadlineProviderKind[] providers = new[]
        {
            DeadlineProviderKind.Reference,
            DeadlineProviderKind.FishMMO
        };
        try
        {
            for (int i = 0; i < providers.Length; i++)
            {
                DeadlineProviderKind provider = providers[i];
                Check.BeginProvider(provider.ToString());
                string providerId = DeadlineProviders.GetProviderId(provider);
                Check.Note("PROVIDER_BEGIN kind=" + provider + " id=" + providerId + " version="
                    + (provider == DeadlineProviderKind.FishMMO ? DeadlineProviders.FishMMOUpstreamCommit : Fixture.BaselineSha));
                ScenariosOn.RunForProvider(provider);
                ScriptComparison.RunForProvider(provider);
                ScenariosOff.RunForProvider(provider);
                ScenariosFacade.RunForProvider(provider);
                Check.Note("PROVIDER_RESULT kind=" + provider + " id=" + providerId + " assertions="
                    + Check.ProviderAssertions.ToString(CultureInfo.InvariantCulture));
            }
            Check.Note("R0 PASS window=" + Fixture.WindowId + " product=" + Fixture.ProductSha + " providers=2 assertions="
                + Check.AssertionCount.ToString(CultureInfo.InvariantCulture));
            Check.WriteReceipt("PASS", "");
            return 0;
        }
        catch (AssertionFailureException exception)
        {
            Check.Note("R0 FAIL window=" + Fixture.WindowId + " label=" + exception.Label + " | actual=" + exception.Detail);
            Check.WriteReceipt("FAIL", exception.Label);
            return 1;
        }
        catch (Exception exception)
        {
            Check.Note("R0 ERROR window=" + Fixture.WindowId + " " + exception.GetType().Name + ": " + exception.Message);
            Check.WriteReceipt("ERROR", exception.GetType().Name);
            return 3;
        }
    }
}
