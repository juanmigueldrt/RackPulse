---
name: ef-migrations
origen: `docs/P2-0-foundation.md` y `docs/P3-0-foundation.md`
evidencia: los documentos de base exigen migraciones incrementales con las anteriores intactas; hay tests que comparan el snapshot con el modelo
ultima_verificacion: 2026-12-02
invalidar_cuando: se decida reconstruir el historial de migraciones antes de una primera versión pública
---

# Migraciones de EF Core

- No edites una migración ya confirmada en git ni su `.Designer.cs`. Un cambio de esquema va en una migración nueva.
- Tras cambiar entidades o configuraciones, el snapshot debe coincidir con el modelo. Hay tests que lo comprueban; ejecútalos con `pwsh scripts/verify.ps1 -Filter "FullyQualifiedName~Foundation"`.
- Los ajustes de datos van en clases de actualización idempotentes (`src/RackPulse.Data/Persistence/*DataUpgrade.cs`), llamadas al arrancar. Deben poder ejecutarse dos veces sin cambios.
- Nunca pruebes una migración sobre la base real del usuario. Copia el archivo a una carpeta temporal y migra la copia.
- `docs/P3-0-foundation.md` dice que P3 no admite más migraciones, pero existe una posterior (`UxSiteCategory`). Antes de añadir otra, confirma con el responsable qué regla está vigente.
