using UELib.Types;
using UELib.UnrealScript;

namespace UELib.Core
{
    /// <summary>
    /// Button Property, only in the 227 patch of Unreal. Displays a button in the property window of the editor.
    /// </summary>
    [UnrealRegisterClass]
    public class UButtonProperty : UProperty
    {
        #region Serialized Members

        public string Title;

        #endregion

        /// <summary>
        /// Creates a new instance of the UELib.Core.UButtonProperty class.
        /// </summary>
        public UButtonProperty()
        {
            Type = PropertyType.ButtonProperty;
        }

        protected override void Deserialize()
        {
            base.Deserialize();

            Title = _Buffer.ReadString();
            Record(nameof(Title), Title);
        }

        /// <inheritdoc/>
        public override string GetFriendlyType()
        {
            return $"button<{PropertyDisplay.FormatLiteral(Title)}>";
        }
    }
}
