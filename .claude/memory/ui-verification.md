---
name: ui-verification
origen: cierre de M1, 2026-11-28
evidencia: se dio por arrancada una app que en realidad mostraba el diálogo de runtime ausente; se detectó al tomar la primera captura
ultima_verificacion: 2026-12-02
invalidar_cuando: exista una suite de tests de interfaz automatizada que cubra el arranque y la navegación
---

# Verificar la interfaz de verdad

- Que el proceso siga vivo unos segundos no prueba que la app arrancó. Comprueba la ventana: captura de pantalla o automatización de UI.
- La app tiene un modo de autoverificación (`src/RackPulse.App/Diagnostics/AutoVerifyRunner.cs`) activado por variables de entorno `RACKPULSE_*`. Sus condiciones exactas están en `docs/onboarding.md`. Úsalo antes de escribir scripts nuevos.
- Evidencias distintas, no intercambiables: compila, pasa tests, arranca, la pantalla se ve bien, la interacción funciona. Di cuál de ellas has comprobado.
- Las capturas del escritorio pueden incluir otras ventanas del usuario. No las subas a servicios externos ni las adjuntes a issues sin recortarlas.
