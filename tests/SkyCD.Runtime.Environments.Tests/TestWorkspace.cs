using System;
using System.IO;

namespace SkyCD.Runtime.Environments.Tests;

/// <summary>Throwaway directory tree removed when the test finishes.</summary>
internal sealed class TestWorkspace : IDisposable
{
    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "skycd-environments-tests",
        Guid.NewGuid().ToString("N"));

    public TestWorkspace()
    {
        Directory.CreateDirectory(Root);
    }

    public string CreateDirectory(string relativePath)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover test directory must not fail the run.
        }
    }
}
