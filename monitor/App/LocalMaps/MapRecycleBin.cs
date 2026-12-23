using System.Runtime.InteropServices;

// Use Explorer's recycle operation. Never fall back to File.Delete or suppress its warnings.
internal static class MapRecycleBin
{
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item, nint name, nint sink);
        void RenameItems(nint items, nint name);
        void MoveItem(nint item, nint folder, nint name, nint sink);
        void MoveItems(nint items, nint folder);
        void CopyItem(nint item, nint folder, nint name, nint sink);
        void CopyItems(nint items, nint folder);
        void DeleteItem(nint item, nint sink);
        void DeleteItems(nint items);
        void NewItem(nint folder, uint attributes, nint name, nint template, nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);

    internal static void Move(string path, nint owner)
    {
        const uint recycleOnDelete = 0x00080000,
            warnBeforePermanentDelete = 0x4000;
        var type = Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!;
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        nint item = 0;
        try
        {
            operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(recycleOnDelete | warnBeforePermanentDelete);
            SHCreateItemFromParsingName(path, 0, new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), out item);
            operation.DeleteItem(item, 0);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool cancelled);
            if (cancelled)
                throw new OperationCanceledException();
            if (File.Exists(path))
                throw new IOException("Windows could not recycle this file.");
        }
        finally
        {
            if (item != 0)
                Marshal.Release(item);
            Marshal.FinalReleaseComObject(operation);
        }
    }
}
