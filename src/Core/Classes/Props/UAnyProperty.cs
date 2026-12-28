using UELib.Types;

namespace UELib.Core
{
    /// <summary>
    /// Any Property, only in the 227 patch of Unreal.
    /// </summary>
    [UnrealRegisterClass]
    public class UAnyProperty : UProperty
    {
        /// <summary>
        /// Creates a new instance of the UELib.Core.UAnyProperty class.
        /// </summary>
        public UAnyProperty()
        {
            Type = PropertyType.AnyProperty;
        }

        /// <inheritdoc/>
        public override string GetFriendlyType()
        {
            return "any";
        }
    }
}
