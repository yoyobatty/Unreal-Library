using UELib.Branch.UE2.Eon;
using UELib.Types;

namespace UELib.Core
{
    /// <summary>
    /// Dynamic Array Property
    /// </summary>
    [UnrealRegisterClass]
    public class UArrayProperty : UProperty
    {
        #region Serialized Members

        public UProperty InnerProperty;

        #endregion

        /// <summary>
        /// Creates a new instance of the UELib.Core.UArrayProperty class.
        /// </summary>
        public UArrayProperty()
        {
            Type = PropertyType.ArrayProperty;
        }

        protected override void Deserialize()
        {
            base.Deserialize();
#if ADVENT
            if (_Buffer.Package.Build == UnrealPackage.GameBuild.BuildName.Advent)
            {
                InnerProperty = EonEngineBranch.SerializeFProperty<UProperty>(_Buffer)!;
                return;
            }
#endif
            InnerProperty = _Buffer.ReadObject<UProperty>();
            Record(nameof(InnerProperty), InnerProperty);
        }

        /// <inheritdoc/>
        public override string GetFriendlyType()
        {
            string innerType = GetFriendlyInnerType();
            // The compiler parses >> as an operator, e.g. array<delegate<OnFinished> >
            return innerType.EndsWith(">") && Package.ImportLinker != null
                ? $"array<{innerType} >"
                : $"array<{innerType}>";
        }

        public override string GetFriendlyInnerType()
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (InnerProperty == null)
            {
                return "@NULL";
            }

            // Older compilers copy these flags from the array
            if (Package.ImportLinker != null)
            {
                // The compiler would parse '>>' as an operator
                return InnerProperty.IsClassType("ClassProperty")
                    ? $" {InnerProperty.GetFriendlyType()} "
                    : InnerProperty.GetFriendlyType();
            }

            return InnerProperty.IsClassType("ClassProperty") || InnerProperty.IsClassType("DelegateProperty")
                ? $" {InnerProperty.FormatFlags()}{InnerProperty.GetFriendlyType()} "
                : (InnerProperty.FormatFlags() + InnerProperty.GetFriendlyType());
        }
    }
}
