# Tune Up (prova temporanea)

Un plugin per Jellyfin 12 che prova cosa sa fare il computer quando deve convertire un film e propone le impostazioni di riproduzione migliori. Non cambia niente da solo.

*A Jellyfin 12 plugin that tries what the computer can do when it has to convert a film, and suggests the best playback settings. It changes nothing by itself.*

## Installarlo

In Jellyfin: Pannello di controllo, Plugin, Repository, `+`, e questo indirizzo:

```
https://raw.githubusercontent.com/Devengreys25/tune-up-prova/main/manifest.json
```

Poi installa **Tune Up** dal catalogo e riavvia Jellyfin. L'indirizzo funziona solo se questo repository è pubblico: Jellyfin lo legge senza accesso a GitHub.

Una versione nuova si prova cambiando `VERSION`, e si pubblica scrivendo lo stesso numero in `PUBLISHED` dopo il sì del proprietario: se le prove passano, zip e catalogo si aggiornano da soli.
