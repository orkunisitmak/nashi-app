using System.IO;
using System.Windows;
using System.Windows.Controls;
using Nashi.Core;
namespace Nashi.Windows;

internal static class LibraryRecoveryChecks
{
    internal static void Run(string root,Action<bool,string> check)
    {
        // library.json stays locked until the window is open. The first change after that must bring the saved history and
        // appearance back into the open window, whichever setting or tool made it.
        const string action="Locked at startup";
        var folder=Path.Combine(root,"Locked library");var item=Path.Combine(root,"Locked item.txt");File.WriteAllText(item,"Nashi");
        var saved=new LibraryStore(folder);saved.Record(action,[item]);saved.SetAppearance("dark");
        var wasDark=Theme.Dark;LibraryStore library;MainWindow window;
        using(new FileStream(Path.Combine(folder,"library.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){library=new(folder);window=new(library:library,checkForUpdates:false,offerToolSetup:false);}
        try
        {
            Theme.Apply("light");check(!Shows(window,action),"The window shows history it could not read");
            library.SetWindowManagement(false);
            check(Shows(window,action),"The open window kept hiding the history after it could be read again");
            check(Theme.Dark,"The open window kept the default appearance after the saved one could be read again");
        }
        finally{window.Close();Theme.Apply(wasDark?"dark":"light");}
    }
    private static bool Shows(DependencyObject parent,string text)=>LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().Any(child=>child is TextBlock block&&block.Text.Contains(text,StringComparison.Ordinal)||Shows(child,text));
}
