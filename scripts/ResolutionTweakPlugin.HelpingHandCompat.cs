using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    private ILHook? _helpingHandHook;

    // Helping Hand 0.2.8 compares physical and logical sizes every tick.
    // Skip just that conditional, leaving orig(self) and the hook chain intact.
    private void PatchHelpingHand()
    {
        if (_helpingHandHook != null) return;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "HelpingHand");
        if (assembly == null) return;
        try
        {
            var callback = assembly.GetType("HelpingHand.Plugin+<>c")?
                .GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
                .SingleOrDefault(m => m.Name.StartsWith("<CreateErrorAvoidersAndHelpers>", StringComparison.Ordinal)
                    && m.GetParameters() is { Length: 2 } args
                    && args[0].ParameterType == typeof(On.RainWorld.orig_Update) && args[1].ParameterType == typeof(RainWorld));
            if (callback == null) return;
            _helpingHandHook = new ILHook(callback, il =>
            {
                var c = new ILCursor(il);
                ILLabel end = null!;
                if (c.TryGotoNext(i => i.MatchLdarg(2), i => i.MatchLdfld<RainWorld>("options"),
                        i => i.MatchBrfalse(out end), i => i.MatchCall<Screen>("get_width"))
                    && il.Instrs.Any(i => i.MatchCall<Screen>("SetResolution"))
                    && il.Instrs.Any(i => i.MatchCallOrCallvirt<Futile>("UpdateScreenWidth")))
                    c.Emit(OpCodes.Br, end);
                else
                    Logger.LogWarning("Unknown Helping Hand resolution check, leaving it intact");
            });
        }
        catch (Exception ex)
        {
            Logger.LogWarning("Helping Hand compatibility unavailable: " + ex.Message);
        }
    }
}
