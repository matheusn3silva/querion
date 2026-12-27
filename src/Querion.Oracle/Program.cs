using System;
using Querion.UI;

namespace Querion.Oracle;

internal static class Program
{
    [STAThread]
    private static void Main() => Startup.Run(() => new OracleProvider());
}
