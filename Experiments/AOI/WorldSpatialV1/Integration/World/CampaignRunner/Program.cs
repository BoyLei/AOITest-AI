using System;
using System.Globalization;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

/// <summary>A21 固定 campaign 黑盒命令行：三席以同一命令、campaign 与 provider 读取逐帧规范 NDJSON 并对照独立真值。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("A21-RUNNER-ERROR " + exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        if (args.Length == 1 && args[0] == "--list")
        {
            StringBuilder builder = new();
            builder.Append("schema=").Append(WorldCampaignCatalog.SchemaVersion).Append('\n');
            builder.Append("fixtureHash=").Append(WorldCampaignCatalog.FixtureHash).Append('\n');
            for (int i = 0; i < WorldCampaignCatalog.Ids.Count; i++)
            {
                string id = WorldCampaignCatalog.Ids[i];
                builder.Append(WorldCampaignCatalog.Describe(id)).Append('\n');
            }

            Console.Out.Write(builder.ToString());
            return 0;
        }

        if (args.Length == 1 && args[0] == "--manifest")
        {
            for (int i = 0; i < WorldCampaignCatalog.Ids.Count; i++)
            {
                string id = WorldCampaignCatalog.Ids[i];
                using WorldFrameDriver manifestDriver = WorldFrameDriver.Create(id, DeadlineProviderKind.Reference);
                Console.Out.WriteLine(manifestDriver.ManifestJson());
            }

            return 0;
        }

        string campaignId = "";
        string providerText = "Reference";
        bool hashOnly = false;
        WorldSession? owner = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--campaign":
                {
                    if (i + 1 >= args.Length)
                    {
                        return Usage("missing campaign id");
                    }
                    campaignId = args[++i];
                    break;
                }
                case "--provider":
                {
                    if (i + 1 >= args.Length)
                    {
                        return Usage("missing provider");
                    }
                    providerText = args[++i];
                    break;
                }
                case "--hash":
                {
                    hashOnly = true;
                    break;
                }
                case "--owner":
                {
                    if (i + 1 >= args.Length)
                    {
                        return Usage("missing owner WorldId:SessionId");
                    }
                    string[] parts = args[++i].Split(':');
                    if (parts.Length != 2 ||
                        !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long worldId) ||
                        !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long sessionId))
                    {
                        return Usage("bad owner format");
                    }

                    owner = new WorldSession(worldId, sessionId);
                    break;
                }
                default:
                {
                    return Usage("unknown argument " + args[i]);
                }
            }
        }

        if (campaignId.Length == 0)
        {
            return Usage("--campaign is required");
        }

        DeadlineProviderKind provider;
        if (providerText == "Reference")
        {
            provider = DeadlineProviderKind.Reference;
        }
        else if (providerText == "FishMMO")
        {
            provider = DeadlineProviderKind.FishMMO;
        }
        else
        {
            return Usage("provider must be Reference or FishMMO");
        }

        using WorldFrameDriver driver = WorldFrameDriver.Create(campaignId, provider, owner);
        driver.Run();
        if (hashOnly)
        {
            StringBuilder summary = new();
            summary.Append("{\"campaign\":").Append(Quote(campaignId));
            summary.Append(",\"provider\":").Append(Quote(provider.ToString()));
            summary.Append(",\"campaignHash\":").Append(Quote(driver.CampaignHash));
            summary.Append(",\"fixtureHash\":").Append(Quote(driver.FixtureHash));
            summary.Append(",\"frames\":").Append(driver.Frames.Count.ToString(CultureInfo.InvariantCulture));
            summary.Append(",\"framesHash\":").Append(Quote(driver.FramesHash));
            summary.Append('}');
            Console.Out.WriteLine(summary.ToString());
            return 0;
        }

        Console.Out.Write(driver.ToNdjson());
        return 0;
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine("A21-RUNNER-USAGE " + message);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage: CampaignRunner --list | --manifest | --campaign <geometry|motion|observer|joint> --provider <Reference|FishMMO> [--owner <WorldId:SessionId>] [--hash]");
    }

    private static string Quote(string value)
    {
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
