SmartGameLocker is a Windows application scaffold for a smart game locker.

assets/
  models/
  catalog/
docs/
  SRDS/
  diagrams/
  survey/
ml-pipeline/
  data/
  notebooks/
scripts/
src/
  SmartGameLocker.Contracts/
  SmartGameLocker.Core/
  SmartGameLocker.Service/
  SmartGameLocker.UI/
  SmartGameLocker.Overlay/
tests/
  SmartGameLocker.Core.Tests/

Dependency rules:
- Core -> Contracts
- Service -> Contracts, Core
- UI -> Contracts, Overlay
- Overlay -> Contracts
- Core.Tests -> Core, Contracts
- UI must not reference Core or Service.
- Overlay must not reference UI.
- Core must not reference Service, UI or Overlay.
- Contracts must not reference any project.

Prerequisites: .NET 8 SDK, Python 3.10+.

Build:
`dotnet build SmartGameLocker.sln`

Test:
`dotnet test`

See [NOTICE.md](NOTICE.md).

NO feature is implemented yet.
