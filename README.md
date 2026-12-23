# Expertex

Internal team workspace. The office PC runs the server. Each employee opens the desktop window.

## Phase 1

- Local login
- Roles: Owner, TeamLead, Developer
- App shell: Home, Tasks, Chat, Reviews, Admin
- Desktop window that loads the server

## Phase 2

- Projects and a task board: To Do, In Progress, In Review, Done
- Assignment, priority, due date, labels
- Comments, attachments, and activity
- Filters: my tasks, person, project, overdue
- Owner and TeamLead create projects and assign work

## Phase 3

- Live chat in `#general` and direct messages
- Mentions with `@`
- Direct message view shows that person's tasks
- Create or mention a task without leaving the chat

## Requirements

- .NET 10 SDK
- SQL Server LocalDB for development, or SQL Server Express on the office PC
- Microsoft Edge WebView2 Runtime

## Run locally

```powershell
dotnet run --project src\AllInOne.Web\AllInOne.Web.csproj
```

Then open `http://localhost:5080` or run:

```powershell
dotnet run --project src\AllInOne.Desktop\AllInOne.Desktop.csproj
```

First desktop launch asks for the server address. Use `http://localhost:5080` on the same PC.

### Seed Owner account

- Email: `owner@allinone.local`
- Password: `ChangeMe!123`

Change this password after the first login. Create other users from **Admin**.

## Office PC

1. Install SQL Server Express and set the connection string in `appsettings.Production.json`.
2. Publish:

```powershell
dotnet publish src\AllInOne.Web\AllInOne.Web.csproj -c Release -o publish\server
dotnet publish src\AllInOne.Desktop\AllInOne.Desktop.csproj -c Release -o publish\desktop
```

3. Run `scripts\install-service.ps1` as Administrator.
4. Copy `publish\desktop` to employee PCs. On first launch enter `http://SERVER-IP:5080`.

The office PC must stay on. If it sleeps, the desktop windows cannot connect.
