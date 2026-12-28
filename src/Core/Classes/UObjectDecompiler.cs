using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UELib.Branch;
using UELib.UnrealScript;

namespace UELib.Core
{
    public partial class UObject : IUnrealDecompilable
    {
        /// <summary>
        /// Decompiles this Object into human-readable code
        /// </summary>
        public virtual string Decompile()
        {
            if (ShouldDeserializeOnDemand)
            {
                Load();
            }

            string output = UnrealConfig.ShowDecompilerNotes
                ? $"// Reference: {GetReferencePath()}\r\n"
                : string.Empty;

            if ((int)this <= 0)
            {
                return output + $"\r\n{UDecompilingState.Tabs}// Cannot decompile a non-export object";
            }

            // FIXME: Won't be detected, an UnknownObject might be a UComponent.
            if (this is UComponent uComponent)
            {
                if (uComponent.TemplateOwnerClass != null)
                {
                    output += $"{UDecompilingState.Tabs}// TemplateOwnerClass: {PropertyDisplay.FormatLiteral(uComponent.TemplateOwnerClass)}\r\n";
                }

                output += $"{UDecompilingState.Tabs}// TemplateOwnerName: {PropertyDisplay.FormatLiteral(uComponent.TemplateName)}\r\n";
            }

            if (Archetype != null)
            {
                output += $"{UDecompilingState.Tabs}// Archetype: {PropertyDisplay.FormatLiteral(Archetype)}\r\n";
            }

            // The same way as in the source of the games. Changes to an inherited object have no class.
            bool isLinked = Package.ImportLinker != null;
            string end = isLinked ? "End Object" : "end object";

            output += UDecompilingState.Tabs;
            output += isLinked
                ? $"Begin Object {(Archetype == null && Class != null ? $"Class={Class.Name} " : string.Empty)}Name={Name}"
                : $"begin object name=\"{Name}\"";
            // If null then we have a new sub-object (not an override)
            if (Archetype == null && !isLinked)
            {
                Debug.Assert(Class != null);
                // ! UE2 compiler does not properly parse a typed reference path, so instead output the qualified identifier loosely.
                output += $" class={Class.GetPath()}";
            }
            output += "\r\n";

            UDecompilingState.AddTabs(1);
            try
            {
                output += DecompileProperties();
            }
            finally
            {
                UDecompilingState.RemoveTabs(1);
            }

            return $"{output}" +
                   $"{UDecompilingState.Tabs}{end}";
        }

        public virtual string FormatHeader()
        {
            return GetReferencePath();
        }

        /// <summary>
        /// Whether this is an object that was declared in the default properties of a UE2 class.
        /// Needs the other packages, because without them we can't tell what a class inherits.
        /// </summary>
        internal bool IsClassSubObject() =>
            Outer is UClass
            && this is not (UField or UTextBuffer)
            && ExportTable != null
            && Class != null
            && !Name.IsNone()
            && Package.ImportLinker != null
            && Package.Version >= 100
            && Package.Version < (uint)PackageObjectLegacyVersion.UE3;

        private IEnumerable<UObject> EnumerateSubObjects() =>
            Package.Objects.Where(obj => obj.Outer == this && obj.IsClassSubObject());

        /// <summary>
        /// A class can declare objects without using them in any of its properties.
        /// </summary>
        internal bool HasSubObjects() => this is UClass && EnumerateSubObjects().Any();

        /// <summary>
        /// Decompiles the objects that the last one mentioned, and in turn the ones that those mention.
        /// </summary>
        private static string DecompileSiblingSubObjects()
        {
            var output = string.Empty;
            var siblings = UDecompilingState.s_siblingSubObjects.ToList();
            UDecompilingState.s_siblingSubObjects.Clear();
            foreach (var sibling in siblings.Where(s => !IsInlined(s)))
            {
                output += DecompileSubObject(sibling);
            }

            return output;
        }

        /// <summary>
        /// Whether this is only a copy of an object that a parent class declared.
        /// </summary>
        internal bool IsInheritedSubObject()
        {
            if (Archetype == null || Package.ImportLinker == null)
            {
                return false;
            }

            if (DeserializationState == 0)
            {
                Load();
            }

            return Properties == null || Properties.Count == 0;
        }

        private static string DecompileSubObject(UObject subObject)
        {
            UDecompilingState.s_inlinedSubObjects![subObject] = true;
            subObject.Load();
            if (subObject.IsInheritedSubObject())
            {
                return string.Empty;
            }

            string objectText = subObject.Decompile().TrimStart('\t', ' ');
            return $"{DecompileSiblingSubObjects()}{UDecompilingState.Tabs}{objectText}\r\n";
        }

        private static bool IsInlined(UObject subObject) =>
            UDecompilingState.s_inlinedSubObjects!.TryGetValue(subObject, out bool isInlined) && isInlined;

        protected string DecompileProperties()
        {
            if ((Properties == null || Properties.Count == 0) && !HasSubObjects())
                return string.Empty;

            string output = string.Empty;
            
            // HACK: Start with a fresh scope.
            var oldState = UDecompilingState.s_inlinedSubObjects;
            UDecompilingState.s_inlinedSubObjects = new Dictionary<UObject, bool>();

            try
            {
                string propertiesText = string.Empty;
                for (int i = 0; i < (Properties?.Count ?? 0); ++i)
                {
                    if (Properties[i].IsInheritedObject())
                    {
                        continue;
                    }

                    //output += $"{UDecompilingState.Tabs}// {Properties[i].Type}\r\n";
                    string propertyText = Properties[i].Decompile();

                    // This is the first element of a static array
                    if (i + 1 < Properties.Count
                        && Properties[i + 1].Name == Properties[i].Name
                        && Properties[i].ArrayIndex <= 0
                        && Properties[i + 1].ArrayIndex > 0)
                    {
                        // Any inlined objects are written in front of the property
                        int nameIndex = propertyText.LastIndexOf(UDecompilingState.Tabs + Properties[i].Name + "=", StringComparison.Ordinal);
                        nameIndex = nameIndex == -1 || propertyText.StartsWith(Properties[i].Name + "=", StringComparison.Ordinal)
                            ? 0
                            : nameIndex + UDecompilingState.Tabs.Length;
                        propertyText = propertyText.Insert(nameIndex + Properties[i].Name.Length, PropertyDisplay.FormatT3DElementAccess("0", Package.Version));
                    }

                    if (this is UClass || IsClassDefaultObject())
                    {
                        propertiesText += DecompileSiblingSubObjects();
                    }

                    propertiesText += $"{UDecompilingState.Tabs}{propertyText.TrimStart('\t', ' ')}\r\n";
                }

                // HACK: Inline sub-objects that we could not inline directly, such as in an array or struct.
                var missingSubObjects = UDecompilingState.s_inlinedSubObjects
                    .Where((k, v) => k.Value == false)
                    .Select(k => k.Key)
                    .ToList();
                foreach (var obj in missingSubObjects.Where(obj => !IsInlined(obj)))
                {
                    output += DecompileSubObject(obj);
                }

                output += propertiesText;

                // And the ones that nothing refers to.
                if (this is UClass)
                {
                    foreach (var obj in EnumerateSubObjects().Where(obj => !IsInlined(obj)))
                    {
                        output += DecompileSubObject(obj);
                    }
                }
            }
            finally
            {
                UDecompilingState.s_inlinedSubObjects = oldState;
                if (this is UClass || IsClassDefaultObject())
                {
                    UDecompilingState.s_siblingSubObjects.Clear();
                }
            }

            return output;
        }
    }
}
