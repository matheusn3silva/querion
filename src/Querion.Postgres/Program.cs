using System;
using Querion.UI;

namespace Querion.Postgres;

internal static class Program
{
    [STAThread]
    private static void Main() => Startup.Run(() => new PostgresProvider());
}
