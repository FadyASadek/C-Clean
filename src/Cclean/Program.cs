using Cclean;
using Cclean.Boundaries;
using Cclean.Safety;

WindowsFileSystemBoundary fileSystem = new();
WindowsProcessInspector processInspector = new();
WindowsToolCommandRunner toolCommandRunner = new();

CcleanApplication application = new(fileSystem, processInspector, toolCommandRunner);
return application.Run(args);
