namespace InventorAssemblyGen.Core.Builders
{
    /// <summary>Converts plan values in millimetres to Inventor API values. The Inventor API expresses lengths in centimetres.</summary>
    public static class InventorUnits
    {
        public static double ToInventorLength(double millimetres) => millimetres / 10.0;
    }
}
