using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.StaticV2.Independent.C01;

/// <summary>只引用公共合同的 C01 独立消费者，不创建世界、不查询活体或运行提供者。</summary>
internal static class Program
{
    private static int assertions;

    public static int Main(string[] args)
    {
        string fault = args.Length == 2 && args[0] == "--fault" ? args[1] : "";
        if (!(args.Length == 0 || args.Length == 2 && args[0] == "--fault" &&
            (fault is "WORLD" or "SESSION" or "SCENE" or "LOCAL" or "EPOCH")))
        {
            Console.Error.WriteLine("Invalid C01 arguments");
            return 2;
        }
        try
        {
            Check(typeof(StaticKey).Assembly == typeof(IAoiWorld).Assembly, "P-C01.CONTRACT_ASSEMBLY");
            Check(typeof(StaticKey).FullName == "WorldSpatial.V1.StaticIndex.StaticKey", "P-C01.FULL_NAME");
            Check(typeof(StaticKey).IsValueType, "P-C01.VALUE_TYPE");
            Check(typeof(StaticKey) != typeof(EntityHandle), "P-C01.SEPARATE_TYPE");
            Check(typeof(StaticKey) != typeof(ObserverHandle), "P-C01.SEPARATE_OBSERVER_TYPE");
            WorldSession owner = new WorldSession(17, 19);
            StaticKey key = new StaticKey(owner, 21, 23, 25);
            StaticKey equal = new StaticKey(new WorldSession(17, 19), 21, 23, 25);
            Check(key.Owner.WorldId == 17 && key.Owner.SessionId == 19, "P-C01.OWNER_FIELDS");
            Check(key.SceneId == 21 && key.LocalId == 23 && key.SceneEpoch == 25, "P-C01.IDENTITY_FIELDS");
            Check(key.Equals(equal) && equal.Equals(key) && key == equal && !(key != equal), "P-C01.VALUE_EQUAL");
            Check(key.Equals((object)equal), "P-C01.BOXED_EQUAL");
            Check(key.GetHashCode() == equal.GetHashCode(), "P-C01.EQUAL_HASH");
            StaticKey named = new StaticKey(Owner: owner, SceneId: 21, LocalId: 23, SceneEpoch: 25);
            Check(named == key, "P-C01.ORIGINAL_NAMED_ARGUMENTS");
            named.Deconstruct(out WorldSession namedOwner, out long namedScene, out long namedLocal, out long namedEpoch);
            Check(namedOwner == owner && namedScene == 21 && namedLocal == 23 && namedEpoch == 25,
                "P-C01.ORIGINAL_DECONSTRUCT");

            (string Label, StaticKey Value)[] variants =
            {
                ("WORLD", new StaticKey(new WorldSession(18, 19), 21, 23, 25)),
                ("SESSION", new StaticKey(new WorldSession(17, 20), 21, 23, 25)),
                ("SCENE", new StaticKey(owner, 22, 23, 25)),
                ("LOCAL", new StaticKey(owner, 21, 24, 25)),
                ("EPOCH", new StaticKey(owner, 21, 23, 26))
            };
            HashSet<StaticKey> identities = new HashSet<StaticKey> { key };
            Dictionary<StaticKey, string> values = new Dictionary<StaticKey, string> { [key] = "base" };
            foreach ((string label, StaticKey variant) in variants)
            {
                // 只在测试结果读取处注入“遗漏此字段就误判相等”，不更改产品或独立预期。
                bool observedEqual = key.Equals(variant);
                if (fault == label)
                {
                    observedEqual = true;
                }
                Check(!observedEqual, "N-C01.FIELD." + label);
                Check(!variant.Equals(key), "P-C01.REVERSE." + label);
                Check(key != variant && !(key == variant), "P-C01.OPERATORS." + label);
                Check(!key.Equals((object)variant), "P-C01.BOXED." + label);
                Check(identities.Add(variant), "P-C01.SET." + label);
                values.Add(variant, label);
                Check(values[variant] == label && values[key] == "base", "P-C01.DICTIONARY." + label);
            }
            Check(identities.Count == 6 && identities.Contains(equal), "P-C01.SET_CARDINALITY");
            Check(values.Count == 6 && values[equal] == "base", "P-C01.DICT_CARDINALITY");
            StaticKey zero = new StaticKey(owner, 0, 0, 1);
            StaticKey signed = new StaticKey(owner, -1, -2, 1);
            StaticKey extreme = new StaticKey(owner, long.MinValue, long.MinValue, long.MaxValue);
            Check(zero.SceneId == 0 && zero.LocalId == 0 && HasRequiredIdentityFields(zero), "P-C01.ZERO_IDS");
            Check(signed.SceneId == -1 && signed.LocalId == -2 && HasRequiredIdentityFields(signed), "P-C01.NEGATIVE_IDS");
            Check(extreme.SceneId == long.MinValue && extreme.LocalId == long.MinValue && HasRequiredIdentityFields(extreme),
                "P-C01.SIGNED_WIDTH");
            Check(zero != signed && signed != extreme && zero != default, "P-C01.LEGAL_NONDEFAULT");
            Check(default(StaticKey).Owner == default && default(StaticKey).SceneEpoch == 0,
                "P-C01.DEFAULT_FIELDS");
            Check(!HasRequiredIdentityFields(default) && key != default, "P-C01.DEFAULT_INVALID_FORM");
            Check(!HasRequiredIdentityFields(new StaticKey(default, 0, 0, 1)) &&
                !HasRequiredIdentityFields(new StaticKey(owner, 0, 0, 0)), "P-C01.INVALID_FORM");
            if (fault.Length != 0)
            {
                Console.Error.WriteLine("FAULT_NOT_HIT " + fault);
                return 4;
            }
            Console.WriteLine("ST-C01 CONTRACT PASS assertions=" + assertions + "; contractsOnly=true; noWorld=true");
            return 0;
        }
        catch (InvalidOperationException error)
        {
            Console.Error.WriteLine("ST-C01 FAIL " + error.Message);
            return error.Message.StartsWith("N-C01.FIELD.", StringComparison.Ordinal) &&
                (fault.Length == 0 || error.Message == "N-C01.FIELD." + fault) ? 1 : 5;
        }
    }

    /// <summary>按冻结合同判断标识最低结构要求；不是活体判断，真实世界存活性由后续 A04 卡验证。</summary>
    private static bool HasRequiredIdentityFields(StaticKey key)
    {
        return key.Owner.WorldId > 0 && key.Owner.SessionId > 0 && key.SceneEpoch > 0;
    }

    private static void Check(bool value, string label)
    {
        assertions++;
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        Console.WriteLine("ASSERT " + label);
    }
}
