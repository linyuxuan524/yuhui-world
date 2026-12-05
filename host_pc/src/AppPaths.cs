using System;
using System.IO;

namespace MosaicConsole
{
    internal static class AppPaths
    {
        internal static string LocalData
        {
            get
            {
                string isolated = Environment.GetEnvironmentVariable("MOSAIC_TEST_DATA_ROOT");
                return String.IsNullOrWhiteSpace(isolated)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                    : Path.GetFullPath(isolated);
            }
        }
    }
}
