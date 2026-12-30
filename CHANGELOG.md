# Journal des versions

Toutes les versions d'Orbiter. Format : [SemVer](https://semver.org/lang/fr/) — `MAJEUR.MINEUR.CORRECTIF`.

## [1.11.2] - 2026-12-30
- Correction : un clic (gauche ou droit) sur la deuxième ligne d'une session enregistrée pouvait afficher « 'System.Windows.Documents.Run' n'est pas un objet Visual ou Visual3D »
- Correction : un double-clic au même endroit n'ouvrait pas la session

## [1.11.1] - 2026-12-04
- Nouvelle icône : un anneau d'orbite autour de l'invite du terminal (programme, fenêtre, installeur et barre des tâches).
- Le logo de la barre du haut et de l'écran d'accueil reprend ce motif, en clair comme en sombre.

## [1.11.0] - 2026-12-04
- Sessions Telnet : pour les switchs, routeurs et anciens équipements sans SSH (négociation de la taille du terminal et du type xterm, envoi de Break). Un avertissement rappelle que Telnet n'est pas chiffré.
- Sessions port série (COM) : console d'un équipement branché en USB-série ou RS-232, avec vitesse, bits de données, parité, bits d'arrêt, contrôle de flux, écho local et envoi de Break.
- Éditeur de session : nouveaux types « Telnet » et « Port série » ; seuls les réglages utiles au type choisi sont affichés.
- Connexion rapide : accepte aussi telnet://hôte[:port] et COM3[:9600].
- Un onglet partagé peut mélanger SSH, Telnet et port série ; le panneau SFTP ne propose que les serveurs SSH.

## [1.10.0] - 2026-12-04
- Un onglet peut maintenant être partagé entre deux serveurs différents : clic droit sur l'onglet (ou bouton de partage) › « Partager avec une autre session », puis choisir une session enregistrée (rangée par dossier) ou une connexion rapide
- Quand l'onglet affiche deux serveurs, une barre « Fichiers de » en haut du panneau SFTP permet de choisir le serveur dont on voit les fichiers ; chaque serveur garde son propre explorateur
- Avec le suivi du dossier du terminal activé, le panneau SFTP passe automatiquement au serveur du terminal sur lequel on clique
- Le titre de l'onglet indique les deux serveurs, et les commandes enregistrées affichent le nom du serveur qui les reçoit
- Les menus contextuels gèrent désormais les sous-menus

## [1.9.0] - 2026-12-04
- Terminal partagé : ouvrez un second terminal sur le même serveur, côte à côte (Ctrl+Maj+D) ou l'un sous l'autre (Ctrl+Maj+E), depuis le nouveau bouton de la barre du haut ou le clic droit sur l'onglet ; Ctrl+Maj+W ferme le terminal actif
- Le terminal actif (liseré coloré) reçoit les commandes enregistrées et c'est lui que suit le panneau SFTP
- Générateur de clés SSH (Ed25519 ou RSA 4096, au format OpenSSH, protégées par passphrase) : bouton « Générer… » dans la fenêtre de session
- Installation d'une clé sur le serveur en un clic : clic droit sur un onglet connecté › « Installer une clé SSH sur ce serveur », puis la session peut passer à la connexion par clé

## [1.8.1] - 2026-11-28
- Filet de sécurité : la version précédente de vos sessions est désormais conservée dans sessions.json.bak à chaque enregistrement
- Un fichier de sessions illisible est mis de côté (sessions.json.corrompu) au lieu d'être écrasé
- Nouvelle variable ORBITER_DATA_DIR pour tester Orbiter avec un dossier de données séparé, sans toucher à ses vraies sessions

## [1.8.0] - 2026-11-28
- Le panneau SFTP peut suivre le dossier du terminal : activez le bouton lien de sa barre d'outils, et chaque cd dans le terminal ouvre le même dossier dans l'explorateur
- Si le serveur ne communique pas encore son dossier courant, Orbiter propose d'y installer un petit script (bash et zsh), sans rien changer à l'affichage du terminal
- Les raccourcis du terminal (Ctrl+F, Ctrl+Maj+C, Ctrl+Maj+V) fonctionnent de façon plus fiable selon le clavier

## [1.7.0] - 2026-11-28
- Dossiers de sessions : rangez vos serveurs par groupe (bouton « Nouveau dossier » sous la liste, ou champ Dossier dans la fenêtre de session)
- Glisser-déposer une session sur un dossier pour l'y ranger ; clic sur un dossier pour le replier ou le déplier (mémorisé)
- Clic droit sur un dossier : nouvelle session dans ce dossier, renommer, supprimer (les sessions sont conservées), tout replier / déplier

## [1.6.0] - 2026-11-28
- Commandes enregistrées : bouton ▶ dans la barre du haut pour envoyer une commande au terminal actif, ou à tous les terminaux connectés en même temps
- Nouvelle fenêtre Paramètres (roue dentée) pour créer, modifier, supprimer et ordonner ses commandes ; une commande peut être exécutée directement ou seulement collée pour être relue avant Entrée

## [1.5.0] - 2026-11-28
- Recherche dans le terminal avec Ctrl+F : résultats surlignés, Entrée / Maj+Entrée pour passer de l'un à l'autre, option respecter la casse (Ctrl+F reste disponible dans vim, nano et htop ; Ctrl+Maj+F ouvre toujours la recherche)
- Liens cliquables dans le terminal : Ctrl+clic ouvre l'adresse dans le navigateur

## [1.4.1] - 2026-11-28
- Orbiter fonctionne désormais avec .NET 10, qui reçoit les correctifs de sécurité jusqu'en 2028 (.NET 8 n'est plus maintenu)
- Fichiers légèrement plus petits

## [1.4.0] - 2026-11-28
- Sauvegarde chiffrée des sessions (bouton disquette) : sessions, mots de passe mémorisés, clés privées et empreintes serveur dans un seul fichier .orbiter protégé par un mot de passe
- Restauration sur n'importe quel PC, même après une réinstallation de Windows : les sessions existantes sont conservées

## [1.3.0] - 2026-11-27
- Orbiter vérifie au démarrage si une nouvelle version est disponible et propose de l'installer
- Mise à jour en un clic : installation automatique puis redémarrage (version installée comme version portable)
- Bouton « Rechercher les mises à jour » dans la fenêtre À propos
- Possibilité d'ignorer une version proposée

## [1.2.1] - 2026-11-27
- Documentation complète de reprise du projet (CLAUDE.md) : architecture, installation d'un nouveau poste, tests, pièges connus
- Correction du script de publication qui produisait un numéro de version à 4 chiffres

## [1.2.0] - 2026-11-27
- L'application s'appelle désormais **Orbiter** (anciennement NovaTerm)
- Reprise automatique des sessions, empreintes et réglages de NovaTerm au premier lancement
- Système de versions : fichier `VERSION`, journal des versions, script `scripts/release.ps1`
- Publication automatique d'une Release GitHub (installeur + version portable) à chaque version

## [1.1.0] - 2026-11-27
- Thème sombre et thème clair, bascule en un clic, suit le thème de Windows par défaut
- Nouvelles boîtes de dialogue modernes (empreinte serveur, confirmations, erreurs, saisie)
- Fenêtre de création de session repensée
- Correction : plantage possible de la fenêtre de session à l'apparition de la barre de défilement

## [1.0.0] - 2026-11-27
- Terminal SSH en onglets (xterm-256color)
- Explorateur SFTP : glisser-déposer, transferts avec progression et annulation, édition à distance
- Tunnels SSH local, distant et SOCKS
- Authentification par mot de passe et clés (OpenSSH, PEM, PuTTY), secrets chiffrés DPAPI
- Vérification des empreintes serveur, connexion rapide
- Installeur Windows et version portable
