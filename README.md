# Tune Up (prova temporanea)

Un plugin per Jellyfin 12 che prova cosa sa fare il computer quando deve convertire un film e propone le impostazioni di riproduzione migliori. Non cambia niente da solo.

*A Jellyfin 12 plugin that tries what the computer can do when it has to convert a film, and suggests the best playback settings. It changes nothing by itself.*

## Installarlo

1. Scheda **Actions**, ultima esecuzione riuscita, in fondo **tune-up**: scarica un file che contiene `tune-up.zip`.
2. Scompatta `tune-up.zip` nella cartella `plugins` di Jellyfin (su Ubuntu `/var/lib/jellyfin/plugins`): deve restare la cartella `TuneUp_0.1.0.0`.
3. Riavvia Jellyfin. La pagina è nel Pannello di controllo, alla voce **Tune Up**.

Su Ubuntu, dalla cartella dove hai scaricato `tune-up.zip`:

```sh
sudo unzip -o tune-up.zip -d /var/lib/jellyfin/plugins
sudo chown -R jellyfin:jellyfin /var/lib/jellyfin/plugins/TuneUp_0.1.0.0
sudo systemctl restart jellyfin
```
