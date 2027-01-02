<p align="center">
  <img src="assets/logo.png" alt="Logo ServerHome" width="96">
</p>

<h1 align="center">ServerHome</h1>

<p align="center">
  Gérez vos serveurs Minecraft depuis Windows, en local ou en SSH.
</p>

![Windows](https://img.shields.io/badge/Windows-WinForms-111827?style=for-the-badge) ![Ubuntu](https://img.shields.io/badge/Serveur-Ubuntu%20%2F%20SSH-111827?style=for-the-badge) ![.NET](https://img.shields.io/badge/.NET_Framework-4.7.2-111827?style=for-the-badge) ![Licence](https://img.shields.io/badge/Usage-non%20commercial-111827?style=for-the-badge)

> **NOTE :** ServerHome est en alpha et peut avoir des bugs. Faites une sauvegarde avant de toucher à un serveur important.

ServerHome est un logiciel gratuit qui permet de créer et gérer des serveurs Minecraft Java depuis Windows, sans taper de commandes. Il se connecte en SSH à une machine Ubuntu, ou héberge les serveurs directement sur votre PC.

## Téléchargement

L'application est dans [`1_Telechargement`](1_Telechargement/server_home_minecraft_alpha.zip) : extraire le zip et lancer `ServerHome.exe`. Rien à installer côté Windows.

Le code source est dans [`2_Code_source`](2_Code_source).

## Fonctionnalités

### Serveurs
Démarrer, arrêter, redémarrer, console, sauvegardes, tâches planifiées, mise à jour d'Ubuntu. Connexion SSH par mot de passe ou par clé.

### Modpacks
Bibliothèque CurseForge et Modrinth, installation et mise à jour, mode manuel pour les modpacks installés à la main (le monde et `server.properties` sont conservés). Un outil de réparation remet en place les bibliothèques Forge et NeoForge manquantes.

### Mods et plugins
Installation guidée des extensions courantes (Chunky, WorldEdit, EssentialsX, spark, CoreProtect, GrimAC…), avec vérification de compatibilité.

### Joueurs
Fiche joueur, inventaire modifiable, kick, ban, liste blanche, anti-triche local (les indices ne sont pas des preuves et rien n'est banni automatiquement).

### Performances et diagnostic
Répartition des cœurs, Folia, DimThread, historique CPU/mémoire, diagnostic des plantages, alertes Discord / Slack / Telegram.

### Divers
Éditeur de fichiers de configuration, profils Administrateur / Modérateur, comptes Linux restreints, Bedrock (Geyser + Floodgate), aide pour l'accès public. 28 langues, dont le français et l'anglais au complet.

## Compatibilité

| **Logiciel serveur** | **Mode distant (Ubuntu)** | **Mode local (Windows)** |
| -------------------- | :-----------------------: | :----------------------: |
| Vanilla              | oui                       | oui                      |
| Paper                | oui                       | oui                      |
| Folia                | oui                       | oui                      |
| Fabric               | oui                       | oui                      |
| Forge                | oui                       | oui                      |
| NeoForge             | oui                       | oui                      |

Java est téléchargé ou sélectionné automatiquement selon la version de Minecraft.

Une application Android ([`ServerHomeMobile`](2_Code_source/ServerHomeMobile)) permet de piloter un serveur Ubuntu depuis un téléphone. Elle est plus limitée que la version Windows.

## Mise en place

Il faut un PC Windows 10/11 et un PC Ubuntu avec un serveur SSH :

```bash
sudo apt update && sudo apt install openssh-server -y
```

Connectez-vous une fois en SSH depuis un terminal pour accepter l'empreinte du serveur, puis utilisez ServerHome.

| Port    | Usage         |
| ------- | ------------- |
| `22`    | SSH           |
| `25565` | Minecraft     |
| `24454` | Certains mods |
| `19132` | Bedrock (UDP) |

## Technologies

| Technologie                | Rôle                        |
| -------------------------- | --------------------------- |
| C# / WinForms (.NET 4.7.2) | Application Windows         |
| SSH.NET                    | Connexion SSH / SFTP        |
| Bash                       | Scripts exécutés sur Ubuntu |
| .NET MAUI                  | Application Android         |
| API CurseForge / Modrinth  | Modpacks et mods            |

## Limites connues

- Les sauvegardes, tâches planifiées et l'éditeur de configuration ne sont pas disponibles en mode local ni sur Android.
- Plusieurs fonctions récentes (Folia, DimThread, anti-triche, comptes restreints, Bedrock) n'ont pas été validées sur tous les serveurs.
- Les profils sont appliqués dans ServerHome seulement : ils ne remplacent pas la sécurité de votre compte SSH.

## Notes

ServerHome n'est pas affilié à Mojang ni à Microsoft. Minecraft est une marque de Mojang Studios.

## Licence

© 2026 Rondolph25. Usage non commercial uniquement : pas de vente ni de monétisation, y compris via des copies ou des forks. Voir [LICENSE](LICENSE).