# Dayro Pulse

Collaborative multi-group task allocation tracker & shared-memory AI assistant under the **Dayro** brand (`Dayro Link`, `Dayro Academy`, `Dayro Pulse`).

## Core Capabilities
- **Self-Service Accounts & Join Codes:** Sign up and automatically join a Task Group via a Unique Join Code (`DP-XXXXXX`) or shareable `/join/{CODE}` invite link.
- **Controlled Free-Tier Quotas (Upgrade-Ready):** Up to **1 created group** and **2 joined groups** per user (`WorkspaceLimitsOptions`).
- **Per-Group Roles & Multi-Assignee Tasks:** `Owner` & `Admin` assign tasks to one or multiple members with automatic effort-point splitting, workload warnings, and 1-click **Copy for WhatsApp**.
- **Personal AI Copilot + Shared Group Memory Bank:** Each user has a private chat thread powered by **Google Gemini Flash** (`Microsoft.Extensions.AI`) that automatically draws from their group's isolated Shared AI Memory Bank, with human-in-the-loop approval cards.
- **3 Persisted Themes in Settings:** **Warm Obsidian**, **Daylight Crisp**, and **Neo-Dark Teal**.
- **Deploy Ready:** `.NET 10 LTS`, EF Core 10 (`SQLite` dev / `Neon PostgreSQL` prod), multi-stage `Dockerfile` for Render.

## Run Locally
```powershell
cd "C:\Users\HP\Desktop\Dayro Pulse"
dotnet run --project src/DayroPulse.Web
```

## Run Tests
```powershell
dotnet test
```
