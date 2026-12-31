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
            "BaseChange", "Attach", "Detach", "ActorEntered", "ActorLeaving", "KillCredit", "AnimEnd",
            "EndedRotation", "InterpolateEnd", "EncroachingOn", "EncroachedBy", "FootZoneChange", "HeadZoneChange",
            "PainTimer", "SpeechTimer", "MayFall", "Probe34", "Die", "Tick", "PlayerTick", "Expired", "Probe39",
            "SeePlayer", "EnemyNotVisible", "HearNoise", "UpdateEyeHeight", "SeeMonster", "SeeFriend",
            "SpecialHandling", "BotDesireability", "Probe48", "Probe49", "Probe50", "Probe51", "Probe52", "Probe53",
            "Probe54", "Probe55", "Probe56", "Probe57", "Probe58", "Probe59", "Probe60", "Probe61", "Probe62", "All"
        };

        private static readonly string[] s_probeNamesUnreal227 =
        {
            "Spawned", "Destroyed", "GainedChild", "LostChild", "OwnerChanged", "Probe5", "Trigger", "UnTrigger",
            "Timer", "HitWall", "Falling", "Landed", "ZoneChange", "Touch", "UnTouch", "Bump", "BeginState",
            "EndState", "BaseChange", "Attach", "Detach", "ActorEntered", "ActorLeaving", "KillCredit", "AnimEnd",
            "EndedRotation", "InterpolateEnd", "EncroachingOn", "EncroachedBy", "FootZoneChange", "HeadZoneChange",
            "PainTimer", "SpeechTimer", "MayFall", "RanInto", "Die", "Tick", "PlayerTick", "Expired", "Probe39",
            "SeePlayer", "EnemyNotVisible", "HearNoise", "UpdateEyeHeight", "SeeMonster", "SeeFriend",
            "SpecialHandling", "BotDesireability", "PhysicsImpact", "Probe49", "Probe50", "Probe51", "Probe52",
            "Probe53", "Probe54", "Probe55", "Probe56", "Probe57", "Probe58", "Probe59", "Probe60", "Probe61",
            "Probe62", "All"
        };

        private static readonly string[] s_probeNamesUnreal2 =
        {
            "Destroyed", "Constructed", "BeginState", "EndState", "GainedChild", "LostChild", "Trigger", "UnTrigger",
            "Timer", "HitWall", "BeginFalling", "Landed", "PhysicsVolumeChange", "Touch", "UnTouch", "Bump",
            "BaseChange", "Attach", "Detach", "ActorEntered", "ActorLeaving", "AnimEnd", "EndedRotation",
            "EncroachingOn", "EncroachedBy", "HeadVolumeChange", "Tick", "PlayerTick", "ActorRangeTransition",
            "AIHearSound", "EnemyNotVisible", "EnemyInMeleeRange", "EnemyNotInMeleeRange", "EnemyInLeapRange",
            "EnemyInvalid", "EnemyRangeTransition", "HearNoise", "MayFall", "NotifyBump", "NotifyPhysicsVolumeChange",
            "NotifyHeadVolumeChange", "NotifyLanded", "NotifyHitWall", "SeeEnemy", "SeeFriend", "SeeOther",
            "SeeAlertFriend", "SpecialHandling", "UpdateEyeHeight", "Probe49", "Probe50", "Probe51", "Probe52",
            "Probe53", "Probe54", "Probe55", "Probe56", "Probe57", "Probe58", "Probe59", "Probe60", "Probe61",
            "Probe62", "All"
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

        private static readonly string[] s_probeNamesUT3 =
        {
            "UnusedProbe0", "Destroyed", "GainedChild", "LostChild", "UnusedProbe4", "UnusedProbe5", "Trigger",
            "UnTrigger", "Timer", "HitWall", "Falling", "Landed", "PhysicsVolumeChange", "Touch", "UnTouch", "Bump",
            "BeginState", "EndState", "BaseChange", "Attach", "Detach", "UnusedProbe21", "UnusedProbe22",
            "UnusedProbe23", "UnusedProbe24", "UnusedProbe25", "UnusedProbe26", "EncroachingOn", "EncroachedBy",
            "PoppedState", "HeadVolumeChange", "PostTouch", "PawnEnteredVolume", "MayFall", "PushedState",
            "PawnLeavingVolume", "Tick", "PlayerTick", "ModifyVelocity", "UnusedProbe39", "SeePlayer",
            "EnemyNotVisible", "HearNoise", "UpdateEyeHeight", "SeeMonster", "UnusedProbe45", "SpecialHandling",
            "BotDesireability", "NotifyBump", "NotifyPhysicsVolumeChange", "UnusedProbe50",
            "NotifyHeadVolumeChange", "NotifyLanded", "NotifyHitWall", "UnusedProbe54", "PreBeginPlay",
            "UnusedProbe56", "PostBeginPlay", "UnusedProbe58", "PhysicsChangedFor", "ActorEnteredVolume",
            "ActorLeavingVolume", "UnusedProbe62", "All"
        };

        private string FormatIgnores()
        {
            if (IgnoreMask == ulong.MaxValue)
            {
                return string.Empty;
            }

            var ignoredFunctions = EnumerateFields<UFunction>()
                                   .Where(field => !field.FunctionFlags.HasFlag(FunctionFlag.Defined) && CanIgnore(field))
                                   .Select(field => (string)field.Name)
                                   .ToList();

            // These are engine probe events, which only set a bit in the mask
            bool isUT3 = Package.Build.Name == UnrealPackage.GameBuild.BuildName.UT3;
            if (Package.Version < (uint)PackageObjectLegacyVersion.UE3 || isUT3)
            {
                string[] probeNames = Package switch
                {
                    { IsUnreal227: true } => s_probeNamesUnreal227,
                    { Version: < 100 } => s_probeNamesUE1,
                    { Build.Name: UnrealPackage.GameBuild.BuildName.Unreal2 or UnrealPackage.GameBuild.BuildName.Unreal2XMP } => s_probeNamesUnreal2,
                    _ => isUT3 ? s_probeNamesUT3 : s_probeNamesUE2
                };
                ignoredFunctions = probeNames
                    .Where((_, i) => (IgnoreMask & (1UL << i)) == 0)
                    .Concat(ignoredFunctions)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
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

        /// <summary>
        /// The compiler only accepts class functions for 'ignores', not functions of other states.
        /// </summary>
        private bool CanIgnore(UFunction function) =>
            Package.ImportLinker == null
            || Outer is not UClass @class
            || new UStruct[] { @class }
                .Concat(@class.EnumerateSuper())
                .SelectMany(super => super.EnumerateFields<UFunction>())
                .Any(field => string.Equals(field.Name, function.Name, StringComparison.OrdinalIgnoreCase));

        protected string FormatFunctions()
        {
            // Remove functions from parent state, e.g. when overriding states.
            var definedFunctions = GetType() == typeof(UState)
                ? EnumerateFields<UFunction>()
                    // If the state has no 'ignores', functions without a body were declared like that in the source, e.g. `function Bump(Actor Other);`
                    .Where(field => field.FunctionFlags.HasFlag(FunctionFlag.Defined) || IgnoreMask == ulong.MaxValue || !CanIgnore(field))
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
