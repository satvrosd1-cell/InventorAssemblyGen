using System;

namespace InventorAssemblyGen.Core.Builders
{
    public enum CadSaveAction { Save, SaveAs, Refuse }

    /// <summary>
    /// Decides how a generated document is written to its planned path. Inventor rejects SaveAs to the path a document
    /// already has (E_INVALIDARG on 2027.1), so a document saved once is saved in place from then on; any other existing
    /// file at the target is someone's CAD file and is never overwritten.
    /// </summary>
    public static class CadFileSave
    {
        public static CadSaveAction Decide(string currentFullFileName, string targetPath, bool targetExists)
        {
            if (!string.IsNullOrEmpty(currentFullFileName) &&
                string.Equals(System.IO.Path.GetFullPath(currentFullFileName), System.IO.Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                return CadSaveAction.Save;
            }

            return targetExists ? CadSaveAction.Refuse : CadSaveAction.SaveAs;
        }

        /// <summary>Writes <paramref name="document"/> (an Inventor Document) to <paramref name="path"/> per <see cref="Decide"/>.</summary>
        public static void SaveTo(Inventor.Document document, string path)
        {
            switch (Decide(document.FullFileName, path, System.IO.File.Exists(path)))
            {
                case CadSaveAction.Save:
                    document.Save();
                    break;
                case CadSaveAction.SaveAs:
                    document.SaveAs(path, false);
                    break;
                default:
                    throw new System.IO.IOException(
                        $"'{path}' already exists. Choose an empty output folder; existing files are never overwritten.");
            }
        }
    }
}
