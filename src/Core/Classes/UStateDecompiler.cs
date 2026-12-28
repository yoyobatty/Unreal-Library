#if DECOMPILE
using System;
using System.Linq;
using UELib.Branch;
using UELib.Flags;

namespace UELib.Core
{
    public partial class UState
    {
        /// <summary>
        /// Decompiles this object into a text format of:
        ///
        /// [FLAGS] state[()] NAME [extends NAME]
        /// {
        ///     [ignores Name[,Name];]
        ///
        ///     [FUNCTIONS]
        ///
        /// [STATE CODE]
        /// };
        /// </summary>
        /// <returns></returns>
        public override string Decompile()
        {
            string content = FormatHeader() + UnrealConfig.PrintBeginBracket();
            UDecompilingState.AddTabs(1);

            string locals = FormatLocals();
            if (locals != string.Empty)
            {
                content += "\r\n" + locals;
            }

            content += FormatIgnores() +
                       FormatConstants() +
                       FormatFunctions();
            string script = DecompileScript();
            if (script != string.Empty && !content.EndsWith("\n"))
            {
                content += "\r\n";
            }

            content += script;
            UDecompilingState.RemoveTabs(1);
            content += UnrealConfig.PrintEndBracket();
            return content;
        }

        private string GetAuto()
        {
            return HasStateFlag(StateFlag.Auto) ? "auto " : string.Empty;
        }

        private string GetSimulated()
        {
            return HasStateFlag(StateFlag.Simulated) ? "simulated " : string.Empty;
        }

        private string GetEdit()
        {
            return HasStateFlag(StateFlag.Editable) ? "()" : string.Empty;
        }

        public override string FormatHeader()
        {
            var output = $"{GetAuto()}{GetSimulated()}state{GetEdit()} {Name}";
            if (Super != null && Super.Name != Name
                /* Not the same because when overriding states it automatic extends the parent state */)
            {
                output += $" {FormatExtends()} {Super.Name}";
            }

            return output;
        }

        // Names 300 to 363 of the engine
        private static readonly string[] s_probeNamesUE1 =
        {
            "Spawned", "Destroyed", "GainedChild", "LostChild", "Probe4", "Probe5", "Trigger", "UnTrigger", "Timer",
            "HitWall", "Falling", "Landed", "ZoneChange", "Touch", "UnTouch", "Bump", "BeginState", "EndState",
            "BaseChange", "Attach", "Detach", "ActorEntered", "ActorLeaving", "KillCredit", "AnimEnd", "EndedRotation",
            "InterpolateEnd", "EncroachingOn", "EncroachedBy", "FootZoneChange", "HeadZoneChange", "PainTimer",
            "SpeechTimer", "MayFall", "Probe34", "Die", "Tick", "PlayerTick", "Expired", "Probe39", "SeePlayer",
            "EnemyNotVisible", "HearNoise", "UpdateEyeHeight", "SeeMonster", "SeeFriend", "SpecialHandling",
            "BotDesireability"
        };

        private static readonly string[] s_probeNamesUE2 =
        {
            "Spawned", "Destroyed", "GainedChild", "LostChild", "Created", "Probe5", "Trigger", "UnTrigger", "Timer",
            "HitWall", "Falling", "Landed", "PhysicsVolumeChange", "Touch", "UnTouch", "Bump", "BeginState",
            "EndState", "BaseChange", "Attach", "Detach", "ActorEntered", "ActorLeaving", "ZoneChange", "AnimEnd",
            "EndedRotation", "InterpolateEnd", "EncroachingOn", "EncroachedBy", "NotifyTurningInPlace",
            "HeadVolumeChange", "PostTouch", "PawnEnteredVolume", "MayFall", "CheckDirectionChange",
            "PawnLeavingVolume", "Tick", "PlayerTick", "ModifyVelocity", "CheckMovementTransition", "SeePlayer",
            "EnemyNotVisible", "HearNoise", "UpdateEyeHeight", "SeeMonster", "SeeFriend", "SpecialHandling",
            "BotDesireability", "NotifyBump", "NotifyPhysicsVolumeChange", "AIHearSound", "NotifyHeadVolumeChange",
            "NotifyLanded", "NotifyHitWall", "PostNetReceive", "PreBeginPlay", "BeginPlay", "PostBeginPlay", "Probe58",
            "PhysicsChangedFor", "ActorEnteredVolume", "ActorLeavingVolume", "PrepareForMove", "All"
        };

        private string FormatIgnores()
        {
            if (IgnoreMask == ulong.MaxValue)
            {
                return string.Empty;
            }

            var ignoredFunctions = EnumerateFields<UFunction>()
                                   .Where(field => !field.FunctionFlags.HasFlag(FunctionFlag.Defined))
                                   .Select(field => (string)field.Name)
                                   .ToList();

            // The events that the engine checks for only have a bit
            if (Package.Version < (uint)PackageObjectLegacyVersion.UE3)
            {
                string[] probeNames = Package.Version < 100 ? s_probeNamesUE1 : s_probeNamesUE2;
                ignoredFunctions.InsertRange(0, probeNames.Where((_, i) => (IgnoreMask & (1UL << i)) == 0));
            }

            if (ignoredFunctions.Count == 0)
            {
                return string.Empty;
            }

            var output = $"\r\n{UDecompilingState.Tabs}ignores ";
            for (var i = 0; i < ignoredFunctions.Count; ++i)
            {
                const int ignoresPerRow = 5;
                output += ignoredFunctions[i] +
                          (
                              ignoredFunctions[i] != ignoredFunctions.Last()
                                  ? i % ignoresPerRow == 0 && i >= ignoresPerRow
                                      ? ",\r\n\t" + UDecompilingState.Tabs
                                      : ", "
                                  : ";\r\n"
                          );
            }

            return output;
        }

        protected string FormatFunctions()
        {
            // Remove functions from parent state, e.g. when overriding states.
            var definedFunctions = GetType() == typeof(UState)
                ? EnumerateFields<UFunction>()
                    // A function without a body, e.g. `function Bump(Actor Other);`, is not in the 'ignores' of a state without any.
                    .Where(field => field.FunctionFlags.HasFlag(FunctionFlag.Defined) || IgnoreMask == ulong.MaxValue)
                : EnumerateFields<UFunction>();

            var output = string.Empty;
            foreach (var scriptFunction in definedFunctions.Reverse())
            {
                try
                {
                    string functionOutput = $"\r\n{UDecompilingState.Tabs}{scriptFunction.Decompile()}\r\n";
                    output += functionOutput;
                }
                catch (Exception e)
                {
                    output += $"\r\n{UDecompilingState.Tabs}// F:{scriptFunction.Name} E:{e}";
                }
            }

            return output;
        }
    }
}
#endif
