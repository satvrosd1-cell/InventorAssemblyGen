using System;
using System.Windows;
using InventorAssemblyGen.Core;
using InventorAssemblyGen.AddIn;

namespace InventorAssemblyGen.Launcher
{
    /// <summary>
    /// Simple launcher that connects to Inventor and opens the add-in window.
    /// Run this to start the Inventor Assembly Generator assistant.
    /// </summary>
    class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Console.WriteLine("[InventorAssemblyGen] Connecting to Inventor...");
            
            // Connect to Inventor
            var connector = new InventorConnector();
            if (!connector.IsConnected)
            {
                Console.WriteLine("[ERROR] Cannot connect to Inventor!");
                Console.WriteLine("Make sure Inventor is running, then try again.");
                Console.WriteLine("\nPress any key to exit...");
                Console.ReadKey();
                return;
            }

            Console.WriteLine("[InventorAssemblyGen] Connected to Inventor!");
            Console.WriteLine("[InventorAssemblyGen] Starting assistant window...");
            Console.WriteLine();
            Console.WriteLine("========================================");
            Console.WriteLine("  INVENTOR ASSEMBLY GENERATOR");
            Console.WriteLine("========================================");
            Console.WriteLine();
            Console.WriteLine("A tool window has opened in Inventor.");
            Console.WriteLine("Type your assembly description and click GENERATE.");
            Console.WriteLine();
            Console.WriteLine("Press any key to close this console...");
            
            // Create and show the WPF window (passing dynamic to avoid interop type issues)
            var window = new InventorAssemblyWindow(connector.Application);
            window.Show();
            
            // Keep console alive so window stays open
            Console.WriteLine("The assistant window is now running.");
            Console.WriteLine("Type in the text box and click GENERATE to create assemblies.");
            Console.WriteLine("Press any key to close...");
            
            // Create WPF application and run the window
            var app = new System.Windows.Application();
            app.Run(window);
            
            window.Close();
            connector.Dispose();
        }
    }
}
