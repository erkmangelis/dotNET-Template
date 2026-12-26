// The project's own namespaces, kept here so every file's using list stays sorted whatever the project is named.
#if (UseTokenAuth)
global using MyProject.Server.Auth;
#endif
#if (UsePostgres)
global using MyProject.Server.Data;
#endif
global using MyProject.Server.Infrastructure;
#if (UsePostgres)
global using MyProject.Server.Rooms;
#endif
#if (UseUdp)
global using MyProject.Server.Transport.Udp;
#endif
