using System;
using Querion.UI;

namespace Querion.SqlServer;

internal static class Program
{
    [STAThread]
    private static void Main() => Startup.Run(() => new SqlServerProvider());
}
