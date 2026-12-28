#if DECOMPILE
using System.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UELib.Branch;
using UELib.Flags;

namespace UELib.Core
{
    public partial class UClass
    {
        protected override string CPPTextKeyword => "cpptext";

        /**
         * Structure looks like this, even though said XX.GetFriendlyName() actually it's XX.Decompile() which handles then the rest on its own.
         * class GetName() extends SuperFieldName
         *      FormatFlags()
         *
         * CPPTEXT
         * {
         * }
         *
         * Constants
         * const C.GetFriendlyName() = C.Value
         *
         * Enums
         * enum En.GetFriendlyName()
         * {
         *      FormatProperties()
         * }
         *
         * Structs
         * struct FormatFlags() Str.GetFriendlyName() extends SuperFieldName
         * {
         *      FormatProperties()
         * }
         *
         * Properties
         * var(GetCategoryName) FormatFlags() Prop.GetFriendlyName()
         *
         * Replication
         * {
         *      SerializeToken()
         * }
         *
         * Functions
         * FormatFlags() GetFriendlyName() GetParms()
         * {
         *      FormatLocals()
         *      SerializeToken()
         * }
         *
         * States
         * FormatFlags() state GetFriendlyName() extends SuperFieldName
         * {
         *      FormatIgnores()
         *      FormatFunctions()
         *      SerializeToken();
         * }
         *
         * DefaultProperties
         * {
         * }
         */
        public override string Decompile()
        {
            string content = FormatHeader() +
                       FormatCPPText() +
                       FormatConstants() +
                       FormatEnums() +
                       FormatStructs() +
                       FormatProperties() +
                       FormatReplication() +
                       FormatFunctions() +
                       FormatStates() +
                       FormatDefaultProperties();

            return content;
        }

        /// <summary>
        /// The classes that have to be compiled before this one, because it uses one of their structs or enums.
        /// </summary>
        private IEnumerable<UClass> EnumerateTypeDependencies()
        {
            var supers = new HashSet<UStruct>(EnumerateSuper()) { this };

            return Package.ImportLinker!.GetTypeClasses(this)
                .Where(other => !supers.Contains(other)
                                // The compiler hangs if classes depend on each other in a circle
                                && (IsBefore(other, this) || !DependsOn(other, this)))
                .OrderBy(other => (string)other.Name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// An order that every class agrees on, with the parent classes first.
        /// </summary>
        private static bool IsBefore(UClass a, UClass b)
        {
            int depthA = a.EnumerateSuper().Count();
            int depthB = b.EnumerateSuper().Count();

            return depthA != depthB
                ? depthA < depthB
                : string.CompareOrdinal(a.Name, b.Name) > 0;
        }

        /// <summary>
        /// Whether the compiler ends up at the other class when it has to compile this one first.
        /// </summary>
        private static bool DependsOn(UClass @class, UClass other)
        {
            var visited = new HashSet<UClass>();
            var pending = new Stack<UClass>();
            pending.Push(@class);
            while (pending.Count > 0)
            {
                var next = pending.Pop();
                if (next == other)
                {
                    return true;
                }

                if (!visited.Add(next))
                {
                    continue;
                }

                foreach (var type in @class.Package.ImportLinker!.GetTypeClasses(next))
                {
                    pending.Push(type);
                }

                if (next.Super is UClass { ExportTable: not null } super)
                {
                    pending.Push(super);
                }
            }

            return false;
        }

        /// <summary>
        /// All classes in this package with a struct or enum that is used by a variable of the class.
        /// </summary>
        internal static HashSet<UClass> FindTypeClasses(UClass @class)
        {
            var classes = new HashSet<UClass>();
            var pending = new Stack<UStruct>();
            pending.Push(@class);
            while (pending.Count > 0)
            {
                foreach (var field in pending.Pop().EnumerateFields())
                {
                    if (field is UStruct child)
                    {
                        pending.Push(child);
                        continue;
                    }

                    var property = (field as UArrayProperty)?.InnerProperty ?? field as UProperty;
                    UField? type = property switch
                    {
                        UStructProperty structProperty => structProperty.Struct,
                        UByteProperty byteProperty => byteProperty.Enum,
                        _ => null
                    };

                    if (type?.Outer is UClass { ExportTable: not null } typeClass)
                    {
                        classes.Add(typeClass);
                    }
                }
            }

            return classes;
        }

        [Obsolete("Deprecated", true)]
        public string GetDependencies()
        {
            throw new NotImplementedException();
        }

        [Obsolete("Deprecated", true)]
        private string GetImports()
        {
            throw new NotImplementedException();
        }

        [Obsolete("Deprecated", true)]
        public string GetStats()
        {
            throw new NotImplementedException();
        }

        public override string FormatHeader()
        {
            string output = (IsClassInterface() ? "interface " : "class ") + Name;
            string metaData = DecompileMeta();
            if (metaData != string.Empty)
            {
                output = metaData + "\r\n" + output;
            }

            // Object doesn't have an extension so only try add the extension if theres a SuperField
            if (Super != null
                && !(IsClassInterface() &&
                     string.Compare(Super.Name, "Object", StringComparison.OrdinalIgnoreCase) == 0))
            {
                output += $" {FormatExtends()} {Super.Name}";
            }

            if (IsClassWithin())
            {
                output += $" within {Within.Name}";
            }
#if VENGEANCE
            if (Package.Build == BuildGeneration.Vengeance)
            {
                if (Vengeance_Implements != null && Vengeance_Implements.Any())
                    output += $" implements {string.Join(", ", Vengeance_Implements.Select(i => i.Name))}";
            }
#endif
            string rules = FormatFlags().Replace("\t", UnrealConfig.Indention);
            return output + (string.IsNullOrEmpty(rules) ? ";" : rules);
        }

        /// <summary>
        /// The compiler of UE3 starts with the categories of the parent class, and adds the ones in the source to those.
        /// </summary>
        private IList<int> GetOwnCategories(IList<int> categories, Func<UClass, IList<int>?> selector)
        {
            if (categories == null
                || Package.ImportLinker == null
                || Package.Version < (uint)PackageObjectLegacyVersion.UE3
                || (Super as UClass).Linked() is not { } super)
            {
                return categories!;
            }

            var inherited = selector(super)?
                .Select(index => (string)super.Package.Names[index].Name)
                .ToList() ?? new List<string>();

            return categories
                .Where(index =>
                {
                    int i = inherited.FindIndex(name => string.Equals(name, Package.Names[index].Name, StringComparison.OrdinalIgnoreCase));
                    if (i == -1)
                    {
                        return true;
                    }

                    inherited.RemoveAt(i);
                    return false;
                })
                .ToList();
        }

        private string FormatNameGroup(string groupName, IList<int> enumerableList)
        {
            var output = string.Empty;
            if (enumerableList != null && enumerableList.Any())
            {
                output += "\r\n\t" + groupName + "(";
                try
                {
                    foreach (int index in enumerableList)
                    {
                        output += Package.Names[index].Name + ",";
                    }

                    output = output.TrimEnd(',') + ")";
                }
                catch
                {
                    output += string.Format("\r\n\t/* An exception occurred while decompiling {0}. */", groupName);
                }
            }

            return output;
        }

        private string FormatObjectGroup(string groupName, IList<int> enumerableList)
        {
            var output = string.Empty;
            if (enumerableList != null && enumerableList.Any())
            {
                output += "\r\n\t" + groupName + "(";
                try
                {
                    foreach (int index in enumerableList)
                    {
                        output += Package.GetIndexObjectName(index) + ",";
                    }

                    output = output.TrimEnd(',') + ")";
                }
                catch
                {
                    output += string.Format("\r\n\t/* An exception occurred while decompiling {0}. */", groupName);
                }
            }

            return output;
        }

        private string FormatFlags()
        {
            var output = string.Empty;

            if ((ClassFlags & (uint)Flags.ClassFlags.Abstract) != 0)
            {
                output += "\r\n\tabstract";
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.Transient) != 0)
            {
                output += "\r\n\ttransient";
            }
            else
            {
                // Only do if parent had Transient
                var parentClass = (UClass)Super;
                if (parentClass != null && (parentClass.ClassFlags & (uint)Flags.ClassFlags.Transient) != 0)
                {
                    output += "\r\n\tnotransient";
                }
            }

            if (ObjectFlags.HasFlag(ObjectFlag.Native))
            {
                output += "\r\n\t" + FormatNative();
                if (NativeClassName.Length != 0)
                {
                    output += $"({NativeClassName})";
                }
            }

            if (HasClassFlag(Flags.ClassFlags.NativeOnly))
            {
                output += "\r\n\tnativeonly";
            }

            if (HasClassFlag(Flags.ClassFlags.NativeReplication))
            {
                output += "\r\n\tnativereplication";
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.Config) != 0)
            {
                string inner = ConfigName;
                if (string.Compare(inner, "None", StringComparison.OrdinalIgnoreCase) == 0
                    || string.Compare(inner, "System", StringComparison.OrdinalIgnoreCase) == 0)
                {
                    output += "\r\n\tconfig";
                }
                else output += $"\r\n\tconfig({inner})";
            }
            // The flag needs a config variable, a class without one can still pick the file for its subclasses.
            else if (Super.Linked() is UClass { ConfigName: not null } superClass
                     && ConfigName != null
                     && Package.Build.Generation <= BuildGeneration.UE2_5
                     && ConfigName != superClass.ConfigName
                     && !ConfigName.IsNone()
                     && !superClass.ConfigName.IsNone())
            {
                output += $"\r\n\tconfig({ConfigName})";
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.ParseConfig) != 0)
            {
                output += "\r\n\tparseconfig";
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.PerObjectConfig) != 0)
            {
                output += "\r\n\tperobjectconfig";
            }
            else
            {
                // Only do if parent had PerObjectConfig
                var parentClass = (UClass)Super;
                if (parentClass != null && (parentClass.ClassFlags & (uint)Flags.ClassFlags.PerObjectConfig) != 0)
                {
                    output += "\r\n\tnoperobjectconfig";
                }
            }

#if DNF
            if (Package.Build == UnrealPackage.GameBuild.BuildName.DNF)
            {
                if (HasClassFlag(0x00001000U))
                {
                    output += "\r\n\tobsolete";
                }
            }
            else
#endif
            {
                if ((ClassFlags & (uint)Flags.ClassFlags.EditInlineNew) != 0)
                {
                    output += "\r\n\teditinlinenew";
                }
                else
                {
                    // Only do if parent had EditInlineNew
                    var parentClass = (UClass)Super;
                    if (parentClass != null && (parentClass.ClassFlags & (uint)Flags.ClassFlags.EditInlineNew) != 0)
                    {
                        output += "\r\n\tnoteditinlinenew";
                    }
                }
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.CollapseCategories) != 0)
            {
                output += "\r\n\tcollapsecategories";
            }

#if DNF
            if (Package.Build == UnrealPackage.GameBuild.BuildName.DNF)
            {
                if (HasClassFlag(0x00004000))
                {
                    output += "\r\n\teditinlinenew";
                }
                else
                {
                    // Only do if parent had EditInlineNew
                    var parentClass = (UClass)Super;
                    if (parentClass != null && (parentClass.ClassFlags & 0x00004000) != 0)
                    {
                        output += "\r\n\tnoteditinlinenew";
                    }
                }
            }
            else
#endif
            // TODO: Might indicate "Interface" in later versions
            if (HasClassFlag(Flags.ClassFlags.ExportStructs) && Package.Version < 300)
            {
                output += "\r\n\texportstructs";
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.NoExport) != 0)
            {
                output += "\r\n\tnoexport";
            }

            if (Extends("Actor"))
            {
#if DNF
                if (Package.Build == UnrealPackage.GameBuild.BuildName.DNF)
                {
                    if (HasClassFlag(0x02000))
                    {
                        output += "\r\n\tplaceable";
                    }
                    else
                    {
                        output += "\r\n\tnotplaceable";
                    }
                }
                else
#endif
                {
                    if (Package.Version >= PlaceableVersion)
                    {
                        output += (ClassFlags & (uint)Flags.ClassFlags.Placeable) != 0
                            ? "\r\n\tplaceable"
                            : "\r\n\tnotplaceable";
                    }
                    else if ((ClassFlags & (uint)Flags.ClassFlags.NoUserCreate) != 0)
                    {
                        output += "\r\n\tnousercreate";
                    }
                }
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.SafeReplace) != 0)
            {
                output += "\r\n\tsafereplace";
            }

            // Approx version
            if ((ClassFlags & (uint)Flags.ClassFlags.Instanced) != 0 && Package.Version < 150)
            {
                output += "\r\n\tinstanced";
            }

            if ((ClassFlags & (uint)Flags.ClassFlags.HideDropDown) != 0)
            {
                output += "\r\n\thidedropdown";
            }

            if (Package.Build == UnrealPackage.GameBuild.BuildName.UT2004)
            {
                if (HasClassFlag(Flags.ClassFlags.CacheExempt))
                {
                    output += "\r\n\tcacheexempt";
                }
            }

            if (Package.Version >= 749 && Super != null)
            {
                if (ForceScriptOrder && !((UClass)Super).ForceScriptOrder)
                {
                    output += "\r\n\tforcescriptorder(true)";
                }
                else if (!ForceScriptOrder && ((UClass)Super).ForceScriptOrder)
                    output += "\r\n\tforcescriptorder(false)";
            }

            if (DLLBindName != null
                && string.Compare(DLLBindName, "None", StringComparison.OrdinalIgnoreCase) != 0)
            {
                output += $"\r\n\tdllbind({DLLBindName})";
            }

            //if (ClassDependencies != null) foreach (var dependency in ClassDependencies)
            //{
            //    var obj = dependency.Class;
            //    if (obj != null && (int)obj > (int)this && obj != Super)
            //    {
            //        output += $"\r\n\tdependson({obj.Name})";
            //    }
            //}

            if (Package.ImportLinker != null
                && Package.Version < (uint)PackageObjectLegacyVersion.UE3
                // The compiler of Unreal 2 doesn't know the word
                && Package.Build.Name is not (UnrealPackage.GameBuild.BuildName.Unreal2 or UnrealPackage.GameBuild.BuildName.Unreal2XMP))
            {
                output = EnumerateTypeDependencies()
                    .Aggregate(output, (current, dependency) => $"{current}\r\n\tdependson({dependency.Name})");
            }

            output += FormatNameGroup("dontsortcategories", DontSortCategories);
            output += FormatNameGroup("hidecategories", GetOwnCategories(HideCategories, super => super.HideCategories));
            // TODO: Decompile ShowCategories (but this is not possible without traversing the super chain)

#if DNF
            if (Package.Build == UnrealPackage.GameBuild.BuildName.DNF)
            {
                // FIXME: Store this data in UClass
                //output += FormatNameGroup("tags", new List<int>());
                // ...UnTags

                // Maybe dnfBool?
                //if (HasClassFlag(0x1000))
                //{
                //    output += "\r\n\tobsolete";
                //}
                if (HasClassFlag(0x2000000))
                {
                    output += "\r\n\tnativedestructor";
                }

                if (HasClassFlag(0x1000000))
                {
                    output += "\r\n\tnotlistable";
                }
                else
                {
                    var parentClass = (UClass)Super;
                    if (parentClass != null && parentClass.HasClassFlag(0x1000000))
                    {
                        output += "\r\n\tlistable";
                    }
                }
            }
#endif
#if GIGANTIC
            if (Package.Build == UnrealPackage.GameBuild.BuildName.Gigantic)
            {
                if ((ClassFlags & (ulong)Branch.UE3.GIGANTIC.EngineBranchGigantic.ClassFlags.JsonImport) != 0)
                {
                    output += "\r\n\tjsonimport";
                }
            }
#endif
#if AHIT
            if (Package.Build == UnrealPackage.GameBuild.BuildName.AHIT)
            {
                if ((ClassFlags & (uint)Flags.ClassFlags.AHIT_AlwaysLoaded) != 0)
                {
                    output += "\r\n\tAlwaysLoaded";
                }
                if ((ClassFlags & (uint)Flags.ClassFlags.AHIT_IterOptimized) != 0)
                {
                    output += "\r\n\tIterationOptimized";
                }
            }
#endif

            output += FormatNameGroup("classgroup", ClassGroups);
            output += FormatNameGroup("autoexpandcategories", AutoExpandCategories);
            output += FormatNameGroup("autocollapsecategories", AutoCollapseCategories);
            output += FormatObjectGroup("implements", ImplementedInterfaces);

            return output + ";\r\n";
        }

        const ushort VReliableDeprecation = 189;

        public string FormatReplication()
        {
            if (DataScriptSize <= 0)
            {
                return string.Empty;
            }

            var replicatedObjects = new List<IUnrealNetObject>();
            replicatedObjects.AddRange(EnumerateFields<UProperty>()
                .Where(prop => prop.PropertyFlags.HasFlag(PropertyFlag.Net)
                    && prop.RepOffset != ushort.MaxValue)
                .Reverse());

            if (Package.Version < VReliableDeprecation)
            {
                replicatedObjects.AddRange(EnumerateFields<UFunction>()
                    .Where(func => func.FunctionFlags.HasFlag(FunctionFlag.Net)
                        && func.RepOffset != ushort.MaxValue)
                    .Reverse());
            }

            if (replicatedObjects.Count == 0)
            {
                return string.Empty;
            }

            var statements = new Dictionary<uint, List<IUnrealNetObject>>();
            replicatedObjects.Sort((ro, ro2) => ro.RepKey.CompareTo(ro2.RepKey));
            if (Package.ImportLinker != null)
            {
                // The key also has the reliable flag in it, but the conditions have to stay in their order.
                replicatedObjects = replicatedObjects.OrderBy(ro => ro.RepOffset).ToList();
            }

            for (var netIndex = 0; netIndex < replicatedObjects.Count; ++netIndex)
            {
                var firstObject = replicatedObjects[netIndex];
                var netObjects = new List<IUnrealNetObject> { firstObject };
                for (int nextIndex = netIndex + 1; nextIndex < replicatedObjects.Count; ++nextIndex)
                {
                    var nextObject = replicatedObjects[nextIndex];
                    if (nextObject.RepOffset != firstObject.RepOffset
                        || nextObject.RepReliable != firstObject.RepReliable
                       )
                    {
                        netIndex = nextIndex - 1;
                        break;
                    }

                    netObjects.Add(nextObject);
                }

                netObjects.Sort((o, o2) => string.Compare(o.Name, o2.Name, StringComparison.Ordinal));
                if (!statements.ContainsKey(firstObject.RepKey))
                    statements.Add(firstObject.RepKey, netObjects);
            }

            replicatedObjects.Clear();

            var output = new StringBuilder($"\r\nreplication{UnrealConfig.PrintBeginBracket()}");
            UDecompilingState.AddTab();

            foreach (var statement in statements)
            {
                try
                {
                    var pos = (ushort)(statement.Key & 0x0000FFFF);
                    var rel = Convert.ToBoolean(statement.Key & 0xFFFF0000);

                    output.Append("\r\n" + UDecompilingState.Tabs);
                    if (!UnrealConfig.SuppressComments && UnrealConfig.ShowDecompilerNotes)
                    {
                        output.AppendFormat("// Pos:0x{0:X3}\r\n{1}", pos, UDecompilingState.Tabs);
                    }

                    ByteCodeManager.Deserialize();
                    ByteCodeManager.JumpTo(pos);
                    string statementCode;
                    try
                    {
                        statementCode = ByteCodeManager.CurrentToken.Decompile();
                    }
                    catch (EndOfStreamException)
                    {
                        throw;
                    }
                    catch (Exception e)
                    {
                        statementCode = $"/* An exception occurred while decompiling condition ({e}) */";
                    }

                    string statementType = Package.Version < VReliableDeprecation
                        ? rel ? "reliable" : "unreliable"
                        : string.Empty;
                    string statementFormat = statementType != string.Empty
                        ? $"{statementType} if({statementCode})"
                        : $"if({statementCode})";
                    output.Append(statementFormat);

                    UDecompilingState.AddTab();
                    // NetObjects
                    for (var i = 0; i < statement.Value.Count; ++i)
                    {
                        bool shouldSplit = i % 2 == 0;
                        if (shouldSplit)
                        {
                            output.Append("\r\n" + UDecompilingState.Tabs);
                        }

                        var netObject = statement.Value[i];
                        output.Append(netObject.Name);

                        bool isNotLast = i != statement.Value.Count - 1;
                        output.Append(isNotLast ? ", " : ";");
                    }

                    UDecompilingState.RemoveTab();

                    // IsNotLast
                    if (statements.Last().Key != statement.Key)
                    {
                        output.Append("\r\n");
                    }
                }
                catch (EndOfStreamException)
                {
                    break;
                }
                catch (Exception e)
                {
                    output.AppendFormat("/* An exception occurred while decompiling a statement! ({0}) */", e);
                }
            }

            UDecompilingState.RemoveTab();
            output.Append(UnrealConfig.PrintEndBracket() + "\r\n");
            return output.ToString();
        }

        private string FormatStates()
        {
            var output = string.Empty;
            foreach (var scriptState in EnumerateFields<UState>().Reverse())
            {
                output += "\r\n" + scriptState.Decompile() + "\r\n";
            }

            return output;
        }

        public IEnumerable<string> ExportableExtensions => new List<string> { "uc" };

        public bool CanExport()
        {
            return (int)this > 0;
        }

        public void SerializeExport(string desiredExportExtension, Stream exportStream)
        {
            string data = Decompile();
            var stream = new StreamWriter(exportStream);
            stream.Write(data);
        }
    }
}
#endif
