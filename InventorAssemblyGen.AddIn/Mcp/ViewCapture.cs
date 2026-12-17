using System;
using Inventor;
using InventorAssemblyGen.Core.Mcp;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary>Screenshots of the active view via <c>View.SaveAsBitmap</c>, restoring the camera unless asked not to.</summary>
    public static class ViewCapture
    {
        public static byte[] Capture(Inventor.Application app, string direction, int? width, int? height, bool keepView)
        {
            if (!ToolRules.IsKnownDirection(direction))
                throw new ToolArgumentException($"Unknown direction '{direction}'.", nameof(direction));

            View view = app.ActiveDocument == null ? null : app.ActiveView;
            if (view == null)
                throw new ToolException(PipeErrorCodes.NoActiveDocument, "No active document view to capture.");

            int w = ToolRules.ResolveImageSize(width, view.Width, "width");
            int h = ToolRules.ResolveImageSize(height, view.Height, "height");

            SavedCamera saved = null;
            byte[] png;
            try
            {
                if (ToolRules.TryMapDirection(direction, out ViewOrientationTypeEnum orientation))
                {
                    saved = keepView ? null : SavedCamera.From(app, view.Camera);
                    Camera camera = view.Camera;
                    camera.ViewOrientationType = orientation;
                    camera.Fit();
                    camera.ApplyWithoutTransition();
                }
                png = SaveBitmap(view, w, h);
            }
            catch (Exception)
            {
                // Best-effort restore so a failed capture does not leave the user's view changed; the original error wins.
                if (saved != null)
                {
                    try { saved.ApplyTo(view.Camera); }
                    catch (Exception) { /* reported via the original exception */ }
                }
                throw;
            }

            if (saved != null)
            {
                try
                {
                    saved.ApplyTo(view.Camera);
                }
                catch (Exception ex)
                {
                    throw new ToolException(PipeErrorCodes.Unsupported,
                        "The screenshot was taken but the original camera could not be restored: " + ex.Message);
                }
            }
            return png;
        }

        private static byte[] SaveBitmap(View view, int width, int height)
        {
            string path = IOPath.Combine(IOPath.GetTempPath(), "InventorAssemblyGen_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                view.SaveAsBitmap(path, width, height);
                if (!IOFile.Exists(path))
                    throw new ToolException(PipeErrorCodes.Unsupported, "Inventor did not write the screenshot file.");
                return IOFile.ReadAllBytes(path);
            }
            finally
            {
                try { if (IOFile.Exists(path)) IOFile.Delete(path); }
                catch (Exception) { /* temp file cleanup is best-effort */ }
            }
        }

        /// <summary>Copies of the camera's eye/target/up vector (plus extents and perspective) taken before reorienting.</summary>
        private sealed class SavedCamera
        {
            private Point _eye;
            private Point _target;
            private UnitVector _up;
            private bool _perspective;
            private double _extentWidth;
            private double _extentHeight;

            public static SavedCamera From(Inventor.Application app, Camera camera)
            {
                TransientGeometry tg = app.TransientGeometry;
                Point eye = camera.Eye, target = camera.Target;
                UnitVector up = camera.UpVector;
                var saved = new SavedCamera
                {
                    _eye = tg.CreatePoint(eye.X, eye.Y, eye.Z),
                    _target = tg.CreatePoint(target.X, target.Y, target.Z),
                    _up = tg.CreateUnitVector(up.X, up.Y, up.Z),
                    _perspective = camera.Perspective
                };
                camera.GetExtents(out saved._extentWidth, out saved._extentHeight);
                return saved;
            }

            public void ApplyTo(Camera camera)
            {
                camera.Perspective = _perspective;
                camera.Eye = _eye;
                camera.Target = _target;
                camera.UpVector = _up;
                camera.SetExtents(_extentWidth, _extentHeight);
                camera.ApplyWithoutTransition();
            }
        }
    }
}
