<div align="center">

# 🟩 ServerHome

### Gestionnaire de serveurs Minecraft pour Ubuntu, piloté depuis Windows

*Connectez-vous en SSH, installez, surveillez et optimisez vos serveurs Minecraft depuis une seule application.*

![Plateforme](https://img.shields.io/badge/Windows-WinForms-0078D6?logo=windows&logoColor=white)
![.NET Framework](https://img.shields.io/badge/.NET_Framework-4.7.2-512BD4?logo=dotnet&logoColor=white)
![Serveur](https://img.shields.io/badge/Serveur-Ubuntu%20%2F%20SSH-E95420?logo=ubuntu&logoColor=white)
![Minecraft](https://img.shields.io/badge/Minecraft-Java-62B47A)
![Langues](https://img.shields.io/badge/Langues-28-informational)

</div>

---

## ✨ Présentation

**ServerHome** est une application Windows (WinForms) qui se connecte par **SSH/SFTP** à une machine **Ubuntu** et gère vos serveurs Minecraft Java sans que vous ayez à taper de commandes : installation, modpacks, extensions, sauvegardes, joueurs, performances et surveillance anti-triche.

Tout se passe sur votre serveur distant. Rien n'est installé sur le PC des joueurs.

### 🪟 Mode local (hébergement sur votre PC Windows)
Sans Ubuntu, ServerHome peut **héberger les serveurs directement sur votre PC**, avec les mêmes fenêtres et le même design que le mode distant.
- **Java et le logiciel serveur** (Vanilla, Paper, Folia, Fabric, Forge, NeoForge) sont téléchargés automatiquement, dans la bonne version.
- Les serveurs sont créés dans le dossier **`ServerHome Serveurs` du Bureau**. Le cache, Java et les données restent dans `ServerHomeData`, à côté de l'exécutable.
- **8 Go de RAM sont réservés à Windows** : le PC reste utilisable pendant que le serveur tourne en arrière-plan.
- Les modpacks CurseForge, les sauvegardes (`ServerHomeData\Backups\Local`), les redémarrages planifiés, l'affinité CPU, Folia/DimThread, RCON et l'anti-triche fonctionnent aussi en local.
- Les tâches planifiées ne s'exécutent que tant que ServerHome est ouvert.

## 🚀 Fonctionnalités

### 🖥️ Serveurs et connexion
- Connexion SSH par mot de passe ou par **clé SSH** (avec activation automatique de la clé).
- **Réutilisation des connexions SSH/SFTP** pour que l'interface reste fluide pendant les relevés.
- Liste des serveurs avec état, démarrage, arrêt et consommation en direct.
- Mise à jour d'Ubuntu, redémarrages planifiés et automatiques.
- Conversion d'un serveur **vanilla vers Paper**.

### 📦 Modpacks
- Installation et **mise à jour de modpacks** (API CurseForge).
- **Bibliothèque de modpacks CurseForge et Modrinth** : recherche par nom, ou champ vide pour parcourir les **plus populaires** (50 résultats, nombre de téléchargements affiché, description du modpack sélectionné), puis choix de la version serveur et installation.
- **Mode manuel** pour les modpacks installés à la main : l'application guide la recherche sur CurseForge tout en **conservant le monde, `server.properties`, etc.**

### 🔌 Extensions, mods et plugins
- Installation guidée de **Chunky, WorldEdit, EssentialsX, Axiom, spark, CoreProtect, GrimAC** et **DimThread**.
- Vérification automatique de compatibilité selon le chargeur (Fabric, Forge, NeoForge, Paper…) et la version de Minecraft.
- Bouton **Supprimer** avec confirmation pour chaque catégorie de mods/plugins.
- Console de commandes personnalisées via **RCON**.

### ⚡ Performances multi-cœurs
- **Répartition des cœurs du processeur** entre serveurs (affinité CPU), enregistrée sur Ubuntu et appliquée à chaque démarrage.
- Conversion vers **Folia** (désactivée automatiquement si la version de Minecraft n'est pas compatible).
- Onglet **DimThread** : une dimension par thread, configuration automatique ou manuelle, avec un maximum égal au nombre de cœurs de la machine.

### 👥 Joueurs et modération
- Fenêtre **Informations joueur** : inventaire avec icônes d'objets, statistiques, avancements, historique.
- **Modifier l'inventaire d'un joueur** (onglet Inventaire) : supprimer un objet (toutes ses piles), ajouter un objet (mods compris, identifiant `mod:objet`) ou vider tout l'inventaire, avec confirmation. Joueur connecté : commandes `clear` / `give` envoyées à la console (ou RCON). Joueur hors ligne : édition de `playerdata/<uuid>.dat` avec copie de secours `.bak-<date>` (5 conservées) ; l'ajout hors ligne demande un monde 1.9+ et au plus 64 objets. Le coffre de l'Ender et les inventaires de mods (sacs, Curios/Baubles) ne sont pas modifiés.
- Icônes d'objets (mods compris) **enregistrées sur votre PC et partagées entre tous vos serveurs**.
- Cache de session pour passer d'un joueur à l'autre sans attendre.
- Historique de modération et journaux.

### 🛡️ Anti-triche universel
- Collecteurs côté serveur pour **Forge, NeoForge, Fabric et Paper** (dossier [`AntiCheatCollectors`](AntiCheatCollectors/README.md)).
- Analyse locale : les indices ne sont **pas des preuves**, et **aucun ban, kick ou commande n'est envoyé automatiquement**.

### 💾 Sauvegardes
- Sauvegardes **manuelles ou automatiques** (toutes les X heures, au choix), stockées dans le dossier `ServerHome data` d'Ubuntu.
- **Restauration** (bouton *Restaurer…* de la fenêtre des sauvegardes, Ubuntu uniquement) : le serveur doit être **arrêté**. Le script vérifie l'archive (archive lisible, aucun chemin ou lien dangereux, pas de fichier spécial, espace disque suffisant), crée une **copie de sécurité `pre-restore-…`** (les 3 dernières sont conservées), remplace les mondes puis extrait la sauvegarde, et **remet l'état précédent en cas d'échec**. Les fichiers absents de la sauvegarde sont conservés.

### ⏰ Tâches planifiées (Ubuntu)
- Page **Avancé → Tâches planifiées** : redémarrer, arrêter, démarrer le serveur ou envoyer une **commande de console** à une heure choisie et pour les **jours de la semaine** voulus (jusqu'à 20 tâches), avec des **avertissements aux joueurs** (jusqu'à 5, de 1 à 120 minutes avant) dont le texte est modifiable.
- Exécuté par le `cron` d'Ubuntu : les tâches continuent **sans que ServerHome soit ouvert**. La liste est validée côté serveur, une anti-duplication évite deux exécutions dans la même minute, et les modifications manuelles de l'entrée cron sont refusées.

### 📈 Historique des performances
- Page **Avancé → Historique des performances** : courbes CPU, mémoire et nombre de joueurs sur 1 h, 6 h, 24 h, 7 jours ou 30 jours, avec un résumé (moyennes, pics, temps en marche). Fonctionne aussi en mode local.
- Un relevé par minute, **uniquement tant que la page du serveur est ouverte** dans ServerHome ; données de la **machine** (pas du seul processus Java), conservées 30 jours dans `ServerHomeData\History`.

### 📝 Éditeur de fichiers de configuration
- Page **Avancé → Fichiers de config** : modifie `server.properties`, `.yml`, `.json`, `.toml`, `.cfg`… du serveur, des dossiers `config`, `plugins`, `defaultconfigs` et `world/serverconfig` (1 Mo maximum, UTF-8 uniquement, BOM et fins de ligne conservés).
- Vérification JSON/YAML avant l'enregistrement, copie `.serverhome-bak` de l'ancienne version (bouton *Charger l'ancienne version*), remplacement atomique, et **refus d'écraser** un fichier modifié entre-temps. Conseil : arrêter le serveur avant de modifier.

### 🔔 Alertes (webhook)
- Page **Avancé → Alertes (webhook)** : ServerHome envoie un message sur un **webhook Discord, Slack ou Telegram** (adresse `https://api.telegram.org/bot<jeton>/sendMessage?chat_id=<id>`, format détecté automatiquement) ou sur toute adresse acceptant un POST JSON `{server, level, type, message, time}` (pour un futur bot).
- Événements : serveur démarré, arrêté, **planté (avec diagnostic)**, mémoire de la machine élevée, suspect de l'anti-triche, **sauvegarde ou restauration effectuée depuis ServerHome**. Délai de répit anti-spam, bouton de test.
- L'adresse est enregistrée **chiffrée** (compte Windows). Les alertes ne partent **que lorsque ServerHome est ouvert** et connecté au serveur : les sauvegardes, redémarrages et tâches lancés par le `cron` d'Ubuntu n'envoient donc pas d'alerte.

### 🩺 Diagnostic des plantages
- Page **Avancé → Diagnostic des plantages** : lit `crash-reports/` et `logs/latest.log` (Forge, NeoForge, Fabric, Paper, Vanilla) et explique la cause probable : mémoire, mauvaise version de Java, port occupé, EULA, dépendance manquante, Mixin, monde corrompu, serveur figé, mod incompatible…
- Propose, **après confirmation et serveur arrêté**, de désactiver un mod suspect (`.jar` → `.jar.disabled`, réversible). Le lien mod → fichier se fait par **nom de fichier** : c'est une piste, pas une certitude.

### 🔐 Profils ServerHome (Administrateur / Modérateur)
- Page **Avancé → Profils ServerHome** (réservée aux administrateurs) : créer, supprimer, changer le mot de passe ou le rôle d'un profil. Les profils sont enregistrés **sur le serveur Ubuntu** (`ServerHomeData/profiles.json`, mode 600), donc partagés entre vos PC ; mots de passe stockés en **PBKDF2-SHA256 salé**, jamais en clair.
- Tant qu'aucun profil n'existe, rien ne change. Dès qu'il y en a un, ServerHome demande un profil après la connexion SSH (5 essais, puis fermeture). Un fichier illisible **refuse l'accès** au lieu de l'ouvrir.
- **Modérateur** : console, démarrer/arrêter/redémarrer, joueurs, kick/ban, inventaires. **Administrateur** : tout le reste (paramètres et RAM, installations, mods, sauvegardes, téléchargement du monde, création/suppression de serveurs, alertes, profils). Toujours au moins un administrateur.
- **Limite** : les profils sont appliqués **dans ServerHome seulement** ; quiconque connaît le mot de passe SSH peut les contourner avec un autre client SSH (et l'application Android ne les applique pas encore). Mot de passe administrateur perdu : supprimer `profiles.json` en SSH. Non utilisés en mode local.

### 🔒 Comptes Linux restreints (vraie isolation)
- Page **Avancé → Comptes Linux restreints** (administrateurs) : crée un vrai compte Linux (`useradd`) qui ne peut **que** lire la console, envoyer des commandes console et démarrer/arrêter vos serveurs. Le mot de passe SSH de votre compte sert à `sudo` une seule fois par opération et n'est jamais enregistré ; les fichiers temporaires (dont le mot de passe du nouveau compte) sont supprimés aussitôt.
- Sur l'écran de connexion, ce compte ouvre une **console réduite** (liste des serveurs, démarrer, arrêter, console, commande). Il n'a ni shell, ni SFTP/scp, ni accès aux fichiers, sauvegardes, mondes ou paramètres : son shell de connexion n'accepte que `serverhome-ctl <commande> <arguments en hexadécimal>`, relayé par `sudo` vers un script root (`/usr/local/lib/serverhome/ctl-<utilisateur>`) qui ne fait que piloter `tmux`.
- Les redirections de ports, X11 et l'agent SSH sont interdits pour ce compte **si** `/etc/ssh/sshd_config.d` est actif (Ubuntu récent) ; sinon ServerHome le signale.
- **Limites** : un modérateur peut lancer n'importe quelle commande console Minecraft (y compris `op`, `stop`). Les scripts sont vérifiés en syntaxe et dans un faux environnement (Git Bash) mais **pas encore sur un vrai Ubuntu**. Non disponible en mode local ni dans l'application Android.

### 🎮 Jeu Bedrock (Geyser + Floodgate)
- Page **Avancé → Jeu Bedrock (crossplay)** : installe **Geyser** et **Floodgate** sur un serveur **Paper / Spigot / Purpur arrêté**, pour que des joueurs Bedrock (téléphone, console, Windows 10/11) rejoignent votre serveur Java.
- Les jars viennent du site officiel **GeyserMC** (`download.geysermc.org`) et sont vérifiés avec la somme **SHA-256** publiée, puis installés par le même circuit sécurisé que les autres plugins (serveur arrêté, type et version vérifiés, aucun fichier écrasé).
- Après un premier démarrage (Geyser crée sa configuration), le bouton **Utiliser la connexion Floodgate** règle `auth-type: floodgate` dans `plugins/Geyser-Spigot/config.yml` (copie `config.yml.serverhome-bak` conservée) : les joueurs Bedrock n'ont alors pas besoin de compte Java.
- **Limites** : le port **UDP 19132** doit être ouvert (pare-feu de l'hébergeur, et `sudo ufw allow 19132/udp` si ufw est actif) ; ServerHome ne le fait pas. Non testé sur un vrai serveur Ubuntu ; mods Forge/Fabric non gérés.

### 🌐 Accès public (facultatif)
- Page **Avancé → Accès public** : aide **facultative** pour que des joueurs se connectent depuis Internet. Elle est **en lecture seule** : rien n'est modifié sur le serveur ni dans votre DNS.
- Elle lit le port (`server-port`), vérifie que le serveur écoute (et pas seulement sur `127.0.0.1`), détecte l'IP publique (demandée à `api.ipify.org` par le serveur), signale un serveur derrière une box/CGNAT, l'état d'`ufw`, et teste une connexion TCP depuis votre PC.
- Elle affiche l'**adresse à partager** et, si vous saisissez un nom de domaine, génère les enregistrements **A/AAAA** (+ **SRV** `_minecraft._tcp` si le port n'est pas 25565) à créer chez votre registrar, ainsi que les commandes `sudo ufw allow` (TCP, et UDP Bedrock si Geyser est installé) à lancer vous-même.
- **Limites** : pas de tunnel (playit.gg non inclus) ; le test UDP de Bedrock est impossible ; un test depuis le même réseau local que le serveur peut être trompeur. Non disponible en mode local. Non testé de bout en bout sur un vrai serveur Ubuntu (mot de passe SSH requis).

### 📱 Application Android (télécommande)
Le dossier [`ServerHomeMobile`](ServerHomeMobile) contient une application **.NET MAUI (Android)** au même style visuel, qui pilote un serveur **Ubuntu via SSH** depuis un téléphone :
- connexion SSH (hôte, port, utilisateur, mot de passe **gardé en mémoire uniquement**), clé d'hôte vérifiée à la première connexion puis refusée si elle change ;
- liste des serveurs, création d'un serveur **Paper** (téléchargement vérifié par SHA-256) ;
- console (démarrer, arrêter, redémarrer, forcer l'arrêt, commandes) via `tmux` ;
- joueurs (op, expulsion, bannissement, liste blanche), fiche joueur avec inventaire et coffre de l'Ender ;
- extensions recommandées (Chunky, WorldEdit, CoreProtect, GrimAC…) via Modrinth, liste et suppression des mods/plugins ;
- alertes anti-triche du journal, répartition des cœurs CPU (limitée au nombre de cœurs), mémoire et `server.properties` ;
- **Diagnostic** : analyse du dernier plantage (même moteur que le logiciel Windows, lecture seule) ;
- **Bedrock** : installation de Geyser/Floodgate depuis GeyserMC (SHA-256, serveur arrêté, Paper seulement) et `auth-type: floodgate` avec sauvegarde ;
- **Accès public** : port, IP publique, pare-feu et commandes `ufw` à lancer soi-même (lecture seule).

Volontairement **absents** du mobile : sauvegardes, téléchargements de fichiers, installation/mise à jour de modpacks (CurseForge/Modrinth, à faire depuis le logiciel Windows), RCON, alertes (un téléphone n'est pas connecté en continu), édition d'inventaire, profils et comptes restreints.
Versions : logiciel Windows 1.1, application Android 1.1. Les nouveaux onglets mobiles compilent mais n'ont **pas** été testés sur un vrai Ubuntu.

Compilation (SDK .NET avec la charge de travail `maui-android`, JDK 17+ et SDK Android) :
```bash
dotnet build ServerHomeMobile -f net11.0-android -c Release
```

### 🌍 Langues
- Interface complète en **français** et en **anglais**, plus 26 autres langues en traduction partielle (allemand, espagnol, italien, portugais, arabe, japonais, chinois, russe, coréen…).

## 📋 Prérequis

| Côté | Nécessaire |
|------|------------|
| **PC** | Windows 10 ou 11, .NET Framework 4.7.2 |
| **Serveur** | Ubuntu avec accès SSH, Java adapté à la version de Minecraft, `tmux` |
| **Optionnel** | RCON activé sur le serveur, clé d'API CurseForge |

## 🔧 Compiler le projet

1. Installez **Visual Studio** avec la charge de travail *Développement .NET Desktop*.
2. Clonez le dépôt :
   ```bash
   git clone https://github.com/Rondolph25/ServerHomeMinecraft.git
   ```
3. Ouvrez `ServerHome.sln` : les paquets NuGet (SSH.NET, Costura.Fody, etc.) se restaurent automatiquement.
4. Compilez en **Debug** ou **Release** et lancez `ServerHome.exe`.

> Les jars anti-triche précompilés se trouvent dans `AntiCheatCollectors/artifacts` et sont embarqués dans l'application. Pour les recompiler, consultez le [README des collecteurs](AntiCheatCollectors/README.md).

## 🗂️ Structure du dépôt

```
ServerHomeMinecraft/
├── Source/                 Code C# de l'application
│   ├── Forms/              Fenêtres principales (connexion, accueil, choix de version, terminal…)
│   ├── Features/           Fonctions et boîtes de dialogue (sauvegardes, alertes, modpacks, inventaire…)
│   ├── AntiCheat/          Anti-triche
│   ├── Local/              Hébergement local Windows
│   ├── Restricted/         Comptes Linux restreints
│   └── Translations/       Langues de l'interface
├── Scripts/                Scripts embarqués exécutés sur Ubuntu (Folia, sauvegardes, cœurs CPU…)
├── AntiCheatCollectors/    Sources Java et jars des collecteurs anti-triche
├── Scriptsh/               Fichiers de configuration d'installation de serveur
├── ServerHomeMobile/       Application Android (.NET MAUI) de contrôle à distance
├── Tests/                  Tests PowerShell (anti-triche, alertes, inventaire, profils, comptes restreints, Bedrock, accès public, restauration, tâches planifiées, outils, global)
├── Directory.Build.targets Enregistrement des sources et ressources embarquées
└── ServerHome.sln
```

## ⚠️ Bon à savoir

- Restauration, tâches planifiées et éditeur de configuration passent par SSH et ne sont **pas disponibles en mode local** ni dans l'application Android. Leurs scripts sont testés avec de faux `tmux`/`crontab`/`date` sous Git Bash, mais **pas encore validés sur un Ubuntu réel** : essayez d'abord sur un serveur de test.
- Plusieurs fonctions récentes (DimThread, Folia, répartition des cœurs, collecteurs anti-triche) ont été compilées mais **pas toutes validées sur un serveur réel**. Faites une sauvegarde avant de les utiliser.
- Les données de l'application sont rangées dans le dossier `ServerHomeData` à côté de l'exécutable. Les icônes sont dans `%LocalAppData%\ServerHomeMinecraft\ItemIcons`.
- Minecraft est une marque de Mojang Studios / Microsoft. Ce projet n'est affilié à aucun des deux.

## 🤝 Contribuer

Les idées et les retours sont les bienvenus : ouvrez une *issue* pour un bug ou une suggestion.

## 📄 Licence

© 2026 Rondolph25. **Usage non commercial uniquement** : vous pouvez utiliser, modifier et partager ServerHome gratuitement, mais il est **interdit de le vendre, de le monétiser ou d'en tirer de l'argent**, y compris en partageant des copies ou des forks. Toute copie doit conserver la licence et l'attribution. Tout usage commercial nécessite l'accord écrit de l'auteur. Voir le fichier [LICENSE](LICENSE).

---

<div align="center">

Fait avec ❤️ pour les administrateurs de serveurs Minecraft.

</div>
