using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace HarukaStudio;
public static class TypeFlags
{
    private static Dictionary<ClassIDType, (bool, bool)> Types;

    public static void SetTypes(Dictionary<ClassIDType, (bool, bool)> types)
    {
        Types = types;
    }

    public static Dictionary<ClassIDType, (bool, bool)> ParseTypes(string json)
    {
        // Keep supported preferences when loading settings from the multi-game build.
        var stored = JsonConvert.DeserializeObject<Dictionary<string, (bool, bool)>>(json);
        var types = new Dictionary<ClassIDType, (bool, bool)>();
        if (stored != null)
        {
            foreach (var entry in stored)
            {
                if (Enum.TryParse<ClassIDType>(entry.Key, out var type) && Enum.IsDefined(type))
                    types[type] = entry.Value;
            }
        }
        // Ensure newly added VFX component types are enabled for parsing even with older saved settings.
        types.TryAdd(ClassIDType.ParticleSystem, (true, false));
        types.TryAdd(ClassIDType.ParticleSystemRenderer, (true, false));
        types.TryAdd(ClassIDType.TrailRenderer, (true, false));
        types.TryAdd(ClassIDType.LineRenderer, (true, false));
        return types;
    }

    public static void SetType(ClassIDType type, bool parse, bool export)
    {
        Types ??= new Dictionary<ClassIDType, (bool, bool)>();
        Types[type] = (parse, export);
    }

    public static bool CanParse(this ClassIDType type)
    {
        if (Types == null)
        {
            return true;
        }
        else if (Types.TryGetValue(type, out var param))
        {
            return param.Item1;
        }

        return false;
    }

    public static bool CanExport(this ClassIDType type)
    {
        if (Types == null)
        {
            return true;
        }
        else if (Types.TryGetValue(type, out var param))
        {
            return param.Item2;
        }

        return false;
    }
}

[Flags]
public enum TypeFlag
{
    None,
    Parse,
    Export,
    Both = Parse | Export,
}
