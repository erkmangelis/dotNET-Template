// The project's own namespaces, kept here so every file's using list stays sorted whatever the project is named.
#if (UseTokenAuth)
global using MyProject.Server.Auth;
#endif
#if (UsePostgres)
global using MyProject.Server.Data;
#endif
global using MyProject.Server.Infrastructure;
global using MyProject.Server.Presence;
global using MyProject.Server.Protocol;
global using MyProject.Server.Rooms;
#if (UseExample)
global using MyProject.Server.Rooms.Dots;
#endif
global using MyProject.Server.Sessions;
global using MyProject.Server.Transport;
#if (UseUdp)
global using MyProject.Server.Transport.Udp;
#endif
