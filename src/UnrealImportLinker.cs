using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UELib.Core;
using UELib.Services;

namespace UELib
{
    /// <summary>
    /// Loads the dependencies of a package to resolve its imported classes, structs, enums and functions.
    ///
    /// Must be assigned to <see cref="UnrealPackage.ImportLinker"/> before initializing the package.
    /// </summary>
    public sealed class UnrealImportLinker : IDisposable
    {
        private readonly UnrealPackage _Root;

        /// Null while the package is loading, or if we couldn't find or load it.
        private readonly Dictionary<string, Dictionary<string, UObject>?> _Packages =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly List<UnrealPackage> _OpenedPackages = new();
        private readonly Dictionary<UObject, UObject> _LinkedObjects = new();
        private readonly Dictionary<UStruct, Dictionary<string, UFunction>> _Functions = new();
        private readonly Dictionary<UStruct, List<UFunction>> _Operators = new();
        private readonly Dictionary<UClass, HashSet<UClass>> _TypeClasses = new();

        private Dictionary<ushort, NativeTableItem>? _Natives;
        private Queue<string>? _PendingNativePackages;
        private readonly HashSet<string> _NativePackages = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Package search paths.
        /// </summary>
        public List<string> Directories { get; }

        /// <summary>
        /// Names of the packages we couldn't find or load.
        /// </summary>
        public ISet<string> MissingPackages { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public UnrealImportLinker(UnrealPackage root) : this(root, FindDirectories(root.PackageDirectory))
        {
        }

        public UnrealImportLinker(UnrealPackage root, IEnumerable<string> directories)
        {
            _Root = root;
            Directories = directories.ToList();
        }

        /// <summary>
        /// Returns the directory itself, and the System folders of the game (and mod) it belongs to.
        /// </summary>
        public static IEnumerable<string> FindDirectories(string packageDirectory)
        {
            var directories = new List<string> { Path.GetFullPath(packageDirectory) };
            var parent = Directory.GetParent(directories[0]);
            for (var i = 0; i < 3 && parent != null; ++i, parent = parent.Parent)
            {
                string path = Path.Combine(parent.FullName, "System");
                if (Directory.Exists(path) && !directories.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    directories.Add(path);
                }
            }

            return directories;
        }

        /// <summary>
        /// Resolves an import.
        /// </summary>
        /// <returns>The imported object, or null if this is not an import or if we couldn't resolve it.</returns>
        public UObject? FindObject(UObject import)
        {
            if (import.ImportTable == null || import.Outer == null)
            {
                return null;
            }

            if (_LinkedObjects.TryGetValue(import, out var linkedObject))
            {
                return linkedObject;
            }

            string path = import.Name;
            var outer = import.Outer;
            for (; outer.Outer != null; outer = outer.Outer)
            {
                path = $"{outer.Name}.{path}";
            }

            var objects = GetPackageObjects(outer.Name);
            if (objects == null || !objects.TryGetValue(path, out linkedObject))
            {
                return null;
            }

            _LinkedObjects.Add(import, linkedObject);
            return linkedObject;
        }

        /// <summary>
        /// Finds a native function by index.
        /// Searches Core and Engine first, followed by the package itself and its dependencies.
        /// </summary>
        public NativeTableItem? FindNative(ushort nativeIndex)
        {
            if (_Natives == null)
            {
                _Natives = new Dictionary<ushort, NativeTableItem>();
                _PendingNativePackages = new Queue<string>(new[] { "Core", "Engine", _Root.PackageName });
            }

            NativeTableItem? item;
            while (!_Natives.TryGetValue(nativeIndex, out item) && _PendingNativePackages!.Count > 0)
            {
                string packageName = _PendingNativePackages.Dequeue();
                if (!_NativePackages.Add(packageName))
                {
                    continue;
                }

                var package = IsRoot(packageName)
                    ? _Root
                    : GetPackageObjects(packageName) != null
                        ? _OpenedPackages.Find(p => IsNamed(p, packageName))
                        : null;
                if (package == null)
                {
                    continue;
                }

                foreach (var function in package.Objects.OfType<UFunction>())
                {
                    if (function.ExportTable != null
                        && function.NativeToken != 0
                        && !_Natives.ContainsKey(function.NativeToken))
                    {
                        _Natives.Add(function.NativeToken, new NativeTableItem(function));
                    }
                }

                foreach (var import in package.Imports.Where(import => import.OuterIndex.IsNull))
                {
                    _PendingNativePackages.Enqueue(import.ObjectName);
                }
            }

            return item;
        }

        /// <summary>
        /// Functions declared in a class or state, by name.
        /// </summary>
        internal Dictionary<string, UFunction> GetFunctions(UStruct type)
        {
            if (_Functions.TryGetValue(type, out var functions))
            {
                return functions;
            }

            functions = new Dictionary<string, UFunction>(StringComparer.OrdinalIgnoreCase);
            foreach (var function in type.EnumerateFields<UFunction>())
            {
                functions[function.Name] = function;
            }

            _Functions.Add(type, functions);
            return functions;
        }

        /// <summary>
        /// Operators declared in a class.
        /// </summary>
        internal List<UFunction> GetOperators(UStruct type)
        {
            if (!_Operators.TryGetValue(type, out var operators))
            {
                operators = type
                    .EnumerateFields<UFunction>()
                    .Where(function => function.IsOperator())
                    .ToList();
                _Operators.Add(type, operators);
            }

            return operators;
        }

        /// <summary>
        /// Classes that declare a struct or enum used by this class.
        /// </summary>
        internal HashSet<UClass> GetTypeClasses(UClass type)
        {
            if (!_TypeClasses.TryGetValue(type, out var classes))
            {
                classes = UClass.FindTypeClasses(type);
                _TypeClasses.Add(type, classes);
            }

            return classes;
        }

        private static bool IsNamed(UnrealPackage package, string packageName) =>
            string.Equals(package.PackageName, packageName, StringComparison.OrdinalIgnoreCase);

        private bool IsRoot(string packageName) => IsNamed(_Root, packageName);

        private Dictionary<string, UObject>? GetPackageObjects(string packageName)
        {
            if (_Packages.TryGetValue(packageName, out var objects))
            {
                return objects;
            }

            // Handle circular dependencies. Returns null while the package is still loading.
            _Packages.Add(packageName, null);

            string? path = Directories
                .SelectMany(directory => new[] { ".u", ".upk", Path.GetExtension(_Root.FullPackageName) }
                    .Select(extension => Path.Combine(directory, packageName + extension)))
                .FirstOrDefault(File.Exists);
            if (path == null)
            {
                MissingPackages.Add(packageName);
                return null;
            }

            bool suppressSignature = UnrealConfig.SuppressSignature;
            UnrealPackage? package = null;
            try
            {
                UnrealConfig.SuppressSignature = true;
                package = UnrealLoader.LoadPackage(path);
                package.ImportLinker = this;
                package.InitializePackage();
            }
            catch (Exception exception)
            {
                LibServices.LogService.SilentException(new UnrealException($"Couldn't link package '{path}'", exception));
                MissingPackages.Add(packageName);
                if (package != null)
                {
                    // Detach the linker, otherwise Dispose would also dispose it.
                    package.ImportLinker = null;
                    package.Dispose();
                }

                return null;
            }
            finally
            {
                UnrealConfig.SuppressSignature = suppressSignature;
            }

            // Close the file so the game can overwrite it. We've already loaded everything we need.
            package.Stream.Dispose();
            _OpenedPackages.Add(package);

            objects = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var obj in package.Objects.Where(obj => obj.ExportTable != null && obj is UField))
            {
                string objectPath = obj.Name;
                for (var outer = obj.Outer; outer != null && outer != package.RootPackage; outer = outer.Outer)
                {
                    objectPath = $"{outer.Name}.{objectPath}";
                }

                if (!objects.ContainsKey(objectPath))
                {
                    objects.Add(objectPath, obj);
                }
            }

            _Packages[packageName] = objects;
            return objects;
        }

        /// <summary>
        /// Removes a package that shares this linker. Otherwise, it would stay in memory until we dispose the linker.
        /// </summary>
        public void Forget(UnrealPackage package)
        {
            void Remove<TKey, TValue>(Dictionary<TKey, TValue> objects) where TKey : UObject
            {
                foreach (var key in objects.Keys.Where(key => key.Package == package).ToList())
                {
                    objects.Remove(key);
                }
            }

            Remove(_LinkedObjects);
            Remove(_Functions);
            Remove(_Operators);
            Remove(_TypeClasses);
        }

        public void Dispose()
        {
            foreach (var package in _OpenedPackages)
            {
                package.ImportLinker = null;
                package.Dispose();
            }

            _OpenedPackages.Clear();
            _LinkedObjects.Clear();
            _Functions.Clear();
            _Operators.Clear();
            _TypeClasses.Clear();
            _Natives = null;
            _NativePackages.Clear();
            _Packages.Clear();
        }
    }

    internal static class UnrealImportLinkerExtensions
    {
        /// <summary>
        /// Replaces an import with the actual object, if we were able to load its package.
        /// </summary>
        internal static T? Linked<T>(this T? obj)
            where T : UObject
        {
            return obj?.ImportTable != null
                ? obj.Package?.ImportLinker?.FindObject(obj) as T ?? obj
                : obj;
        }
    }
}
