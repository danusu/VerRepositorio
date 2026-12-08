# GitHub Activity Monitor

Audita la evolución de tus repositorios sin entrar a GitHub. .NET 10 + ASP.NET Core Minimal API + GitHub REST API; UI de una sola página (sin build). Sin base de datos: consulta en tiempo real con caché de 60 s.

## Uso
```
dotnet user-secrets set "GitHub:Token" "ghp_xxx"     # o variable de entorno GITHUB_TOKEN
dotnet run
```
Abre la URL que muestra la consola. Sin token funciona con repos públicos (60 req/h). El token (fine-grained, permiso *Contents: read* y *Pull requests: read*) permanece en el servidor.

## Qué muestra
- Repos de tu cuenta u organización (públicos y privados con token).
- Ramas: último commit, antigüedad (verde/amarillo/rojo), commits sin integrar en la rama por defecto.
- Historial por rama con filtro por autor/fecha, paginado, exportable a CSV.
- Detalle de commit: archivos, +/− líneas, PR asociado. Actividad por autor.

## API interna
`/api/status`, `/api/repos?owner=`, `/api/repos/{o}/{r}/branches`, `/commits?branch=`, `/commit/{sha}`, `/compare?base=&head=`.

## Limitaciones / siguientes pasos
El historial de commits no registra creación/borrado de ramas ni cambios de permisos (requiere Events API o Webhooks). Persistencia de snapshots (SQL Server) y notificaciones quedan como evolución.
