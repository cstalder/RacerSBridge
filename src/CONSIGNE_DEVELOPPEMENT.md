# Passerelle Racer S → Rouvy et Zwift

Tous les textes de l’application sont en anglais, y compris les libellés, les messages d’état, les erreurs et le journal. La culture d’interface par défaut est `en-US`. Les nombres conservent le format régional du système.

## Avis de sécurité et de responsabilité

Modifier uniquement `DISCLAIMER.md` à la racine pour mettre à jour l’avis anglais. Le projet incorpore ce texte dans l’application et le copie dans le dossier publié que WiX inclut dans le MSI.

Au démarrage, `SafetyNotice.Confirm` précède la création de `ConnectionForm` et la recherche Bluetooth. Le refus, Échap ou la fermeture de la fenêtre quittent l’application. L’acceptation enregistre dans `settings.json` l’empreinte SHA-256 du texte normalisé (`AcceptedDisclaimerVersion`) et la date UTC (`DisclaimerAcceptedAtUtc`). Si le texte change ou si une valeur manque, l’avis réapparaît. Si la sauvegarde échoue, l’application signale l’erreur et l’acceptation vaut pour la session en cours.

Les propriétés persistantes de `BridgeSettings` sont publiques pour que `System.Text.Json` conserve aussi le vélo et les coefficients de puissance.

## Encodage des trames

`MdnsAnnouncement` encode les annonces IPv4 DIRCON et OpenBikeControl (PTR, SRV, TXT et A). Chaque service fournit ses propres propriétés TXT. Le port est en ordre réseau et les longueurs des chaînes comptent les octets UTF-8.

`KETTLERService` décode les mesures et boutons du vélo. `Ftms` centralise le format fixe Indoor Bike Data du bridge (drapeaux 0x0044, little-endian, vitesse en centièmes de km/h, cadence en demi-tr/min et puissance signée en watts). RideOn convertit la vitesse en cm/s et tronque la cadence en tr/min entiers. Les mesures CSC natives restent relayées sans conversion.

## Objectif

Le `LogWriter` horodate chaque ligne affichée et chaque ligne du fichier journal au format local `yyyy-MM-dd HH:mm:ss.fff`. Les messages multilignes sont séparés pour que chacune de leurs lignes reçoive son propre horodatage.

La version publiée est la propriété `Version` de `src/RacerSBridge.csproj`. Une release MSI est déclenchée en poussant une balise `vX.Y.Z` identique à cette valeur. Le workflow `.github/workflows/release.yml` vérifie la version, exécute les tests, publie l’application autonome Windows x64, construit le MSI WiX et le joint à une GitHub Release. Le MSI est renommé `RacerSBridge-vX.Y.Z-x64.msi`; la description de la release contient aussi un lien direct de téléchargement.

Au démarrage, `LatestReleaseChecker` interroge l’API publique des releases GitHub. Si une version supérieure est publiée, l’interface affiche un lien vers sa release (qui contient le MSI). La requête expire après cinq secondes; un HTTP 404 signifie qu’aucune release n’est encore publiée et n’est pas journalisé comme une erreur. Les autres échecs réseau sont écrits dans le journal et ne bloquent pas la connexion au vélo.

La liste « Devices and connections » affiche le vélo BLE réellement connecté avec les champs d’identité lisibles (fabricant, modèle, numéro de série et révisions), puis les clients DIRCON connectés avec leur adresse IP. La ligne « Racer S controls » apparaît dès que le vélo est connecté; son voyant App passe au vert quand le simulateur s’abonne au canal de commandes `0002` ou `0004`. Le voyant « On » est vert quand le lien BLE réel du vélo est actif et rouge après son échec ou sa déconnexion. Le voyant « App » est vert après une négociation DIRCON valide ou un abonnement confirmé par l’application; il est rouge quand l’application est déconnectée. Un tiret gris signifie que le voyant ne s’applique pas à cette ligne. Les abonnements reçus du simulateur sont affichés avec les noms et UUID exacts : Indoor Bike Data (`0x2AD2`) dans FTMS (`0x1826`), Cycling Power Measurement (`0x2A63`) dans Cycling Power (`0x1818`), CSC Measurement (`0x2A5B`) dans Cycling Speed and Cadence (`0x1816`), et les canaux de commande. Le Racer S physique fournit les mesures Kettler et expose aussi son service CSC natif; les données `0x2A5B` sont relayées octet pour octet vers le simulateur, sans reconstruire les révolutions. Les abonnements sont retirés de la liste à la déconnexion du client.

Les réglages persistants sont enregistrés dans `%LOCALAPPDATA%\RacerSBridge\settings.json`. Le nom convivial `SelectedBikeName` mémorise le vélo sélectionné et est utilisé au prochain rafraîchissement de la liste.

Raccorder le Kettler Racer S au simulateur Windows. Le vélo virtuel doit rester sélectionnable dans **Smart trainer** dans Rouvy sur le même PC, afficher les watts et la cadence du Racer S et faire varier l’effort quand Rouvy envoie une pente. Tester ensuite la même chaîne avec Zwift.

## Point de départ

La première validation avec des mesures simulées a confirmé la découverte du home trainer virtuel via mDNS et DIRCON.

- `LocalTrainerDiscovery.cs` publie l’annonce mDNS.
- `DirconSimulator.cs` démarre les serveurs et les annonces réseau. `DirconServer.cs` accepte un client à la fois, filtre l’accès LAN et signale les changements d’état de connexion. `ServeAsync` crée une `DirconSession` par connexion TCP et la libère à la déconnexion.
- `DirconSession.cs` conserve les abonnements et la consigne de chaque client. `HandleRequestAsync` répartit les requêtes entre découverte, lecture, écriture, abonnement et maintien de connexion. Les écritures Ride Remote et FTMS ont chacune leur méthode. L’acquittement DIRCON précède la notification éventuelle. Préserver le suffixe d’abonnement `01 01` envoyé par Rouvy.
- `DirconGatt.cs` décrit les services et caractéristiques du vélo et de la télécommande. Les deux utilisent le même code pour exposer l’identité du Racer S.
- `OpenBikeControlServer.cs` publie les commandes du Racer S comme contrôleur OpenBikeControl réseau pour MyWhoosh, sans remplacer les annonces DIRCON utilisées par Zwift et Rouvy.
- Le démarrage ouvre la fenêtre de connexion. Les écritures sont autorisées par défaut.

## Réutiliser BleBridge.NET

Brancher le simulateur sur le pilote Bluetooth existant. Utiliser `src/BleBridge.NET/BLEGattService/KETTLERService.cs` pour lire `CurrentPowerAsync()` et `RPMAsync()`. Activer les écritures avec `SecuredCommandKettlerAsync(EnableWriteOperations)`, puis passer les watts cibles à `SetPowerAsync()`. Pour la consigne, utiliser l’écriture avec réponse si elle est annoncée, sinon l’écriture sans réponse si c’est la seule capacité disponible. Utiliser le fournisseur BLE existant pour découvrir et ouvrir la console. Le sample `samples/KettlerRacerS/MainViewModel.cs` donne un exemple de la séquence d’initialisation.

Garder la connexion BLE dans BleBridge.NET et la conversion des trames DIRCON/FTMS dans le simulateur. Vérifier le résultat de l’initialisation et la réaction du vélo à une consigne avant de brancher la pente.

## Développement

1. **Identifier la console.** Détecter le Racer S et vérifier qu’il expose le service propriétaire Kettler BLE de la famille `638A…`. Si le service est absent, relever les services exposés et vérifier la compatibilité du pilote BleBridge.NET avec cette console.
2. **Récupérer les mesures réelles.** Lire la puissance mesurée (`638A1003…`) et la cadence (`638A1002…`) par notification si disponible, sinon par lecture. Publier ces mesures dans FTMS Indoor Bike Data (`2AD2`). En cas de perte de liaison, signaler l’état et cesser de publier les anciennes mesures. Garder la consigne et la puissance mesurée distinctes.
3. **Valider une consigne manuelle.** Utiliser le pilote Kettler de BleBridge.NET pour activer les écritures, puis envoyer la consigne avec `SetPowerAsync()`. Vérifier à faible puissance que la console accepte la consigne et que la résistance évolue.
4. **Appliquer la puissance cible de ROUVY.** Appliquer la consigne en watts de ROUVY si elle est présente. En simulation, calculer la cible à partir de la pente et du rapport.
5. **Journaliser les échanges.** Afficher les changements de connexion, les abonnements DIRCON, la pente reçue, les watts calculés et le résultat des écritures BLE. Garder la découverte et l’appairage Rouvy opérationnels pendant l’intégration.

## Mode Racer S

Lors de la récupération d’un service vide, `WindowsGatt.RefreshAsync` demande l’accès au service avec `RequestAccessAsync()`, puis l’ouvre en mode partagé avec `OpenAsync(GattSharingMode.SharedReadAndWrite)`. Journaliser séparément `access`, `shared open` et `uncached read`. Seuls un accès autorisé et une ouverture réussie ou déjà effectuée permettent de poursuivre la lecture hors cache.

La bibliothèque InTheHand cible uniquement `netstandard2.1`. RacerSBridge fournit `WindowsGatt.RefreshAsync` via `RefreshEmptyServiceAsync`. Si InTheHand ne retourne aucune caractéristique, l’application demande une lecture GATT hors cache et journalise le statut Windows, le code ATT éventuel et le nombre de caractéristiques. Le fournisseur relit ensuite via InTheHand en cas de succès. Une erreur Windows est remontée sans tenter d’écriture.

Après la sélection du vélo, InTheHand ouvre explicitement la session avec `Gatt.ConnectAsync()` avant `GetPrimaryServicesAsync()` et la ferme à la libération du périphérique. Le journal indique l’état GATT et le nombre de services primaires. Si la consigne manque, comparer cet état avec celui relevé après la découverte des caractéristiques du service Kettler.

InTheHand et InfoStaDev énumèrent les services dans `InitializeAsync()`. Le bridge charge ensuite les caractéristiques des services utilisés avec `ConnectAsync()`. Le journal distingue une consigne Kettler `100E` absente (avec les UUID trouvés) d’une consigne présente sans droit d’écriture. Dans les deux cas, refuser la connexion en mode écriture.

`ConnectionForm` dépend de `IBLEDeviceDiscovery` et `BLEDeviceCandidate`, définis dans BleBridge.NET. Les fournisseurs `BleBridge.Net.InfoStaDev.BLEDeviceDiscovery` et `BleBridge.Net.InTheHand.BluetoothLE.BLEDeviceDiscovery` implémentent cette interface; RacerSBridge utilise actuellement InTheHand, qui liste les appareils BLE appairés via `GetPairedDevicesAsync()` sans scan de proximité. Le journal indique la durée de `DiscoverAsync()` en millisecondes et le nombre de périphériques nommés après dédoublonnage par identifiant. Le projet cible `net10.0-windows10.0.19041.0` afin que NuGet sélectionne l’assemblage InTheHand spécifique à Windows; le minimum déclaré est Windows 10 version 2004. Chaque candidat porte ses informations d’affichage et sait créer une session `IBLEDevice` pour l’appareil sélectionné. Appairer le Racer S dans Windows avant de rafraîchir la liste et allumer le vélo avant la connexion. Avec les écritures autorisées, le wrapper applique la cible du parcours dès que la pente et le rapport sont connus. Il utilise provisoirement 30 W si la pente arrive avant le rapport.

```powershell
dotnet run
```

Sélectionner le vélo Bluetooth dans la fenêtre et cliquer sur **Connect**. Dans Rouvy sur le même PC, sélectionner **Racer S Virtual** dans **Smart trainer**. La console du simulateur journalise les pentes, les watts cibles et les écritures.

La passerelle estime la vitesse à partir de la cadence pour la télémétrie, sur la base de 18 km/h à 85 tr/min. La cible reste entre 25 et 600 W et la commande varie au maximum de 20 W par mise à jour. En parcours, la cible brute vaut 25 W + 65 × max(0, rapport − 0,75) + 20 × pente (%).

L’annonce réseau expose FTMS (`0x1826`), Cycling Power (`0x1818`) et Cycling Speed and Cadence (`0x1816`). Indoor Bike Data (`0x2AD2`) transmet puissance, vitesse estimée et cadence. Cycling Power Measurement (`0x2A63`) publie séparément la puissance mesurée du Racer S pour les applications proposant une source **Secondary Power**. CSC Measurement (`0x2A5B`) relaie directement les octets reçus de la caractéristique CSC native du Racer S. Le Racer S signale la position capteur `0x0C` (roue arrière) dans Cycling Power ; MyWhoosh peut filtrer cette source, car sa case indique pédale ou pédalier. Dans MyWhoosh, utiliser le mode **LAN** pour le trainer virtuel, puis vérifier si le Racer S apparaît dans **Secondary Power**.

Chaque notification de bouton est journalisée. La case **Allow writes** est cochée par défaut pour appliquer les consignes au vélo et envoyer les touches à Rouvy. La décocher avant de se connecter pour utiliser le mode lecture seule.

## Relais CSC natif

Dans `RacerSBike`, `ReadInitialTargetAsync` lit la consigne de départ et `SubscribeToKettlerAsync` vérifie la disponibilité de la puissance et de la cadence. `SubscribeToCscAsync` initialise séparément le service CSC. Si la lecture des capacités échoue, le bridge tente quand même de recevoir les notifications.

`DirconGatt.DescribeService` décrit les caractéristiques CSC disponibles pour le service `0x1816`. Dans `DirconSession`, `QueueCscMeasurement` place les notifications dans une file de 16 mesures. Si elle est pleine, la nouvelle mesure est ignorée. `SendCscMeasurementsAsync` vérifie encore l’abonnement avant chaque envoi. `ReadSubscription` accepte notamment le suffixe Rouvy et `ReportSubscription` actualise les voyants.

## Commandes intégrées et validation

Pour Rouvy seul, lancer `dotnet test tests/RacerSBridge.Tests --filter FullyQualifiedName~Rouvy`. Les tests unitaires de `RouvyRemoteTests.cs` couvrent l’annonce FC82, l’identité, RideOn 0201 et le filtrage des abonnements. Le nom affiché de l’identité est Racer S Virtual. L’instance mDNS utilise Racer S Virtual Remote pour rester distincte du vélo. Les trois longueurs imbriquées de la réponse d’identité dépendent du nom. Un test d’intégration local vérifie le relais des palettes. `RouvyWorkoutCommandTests.cs` couvre les consignes de puissance, de pente et de rapport.

Avec **Allow writes**, sélectionner **Racer S Virtual** (36866) dans **Smart trainer** et **Racer S Virtual Remote** (36867) dans **Remote control** de Rouvy. Les noms d’instance mDNS sont distincts pour éviter que les enregistrements SRV et TXT se remplacent en cache. La commande annonce FC82 et manufacturer-data=4A0908FC82. Son identité DIRCON est Racer S Virtual. RideOn 0201 laisse les palettes à la télécommande séparée. RideOn 0204 sur le vélo donne priorité au relais intégré de Zwift pour éviter les doubles appuis. Une seule application peut piloter le vélo à la fois.

Le test d’intégration de `ZwiftTests.cs` utilise le serveur DIRCON sur une connexion TCP locale et un vélo simulé. Il rejoue la découverte des services, les abonnements, RideOn et les requêtes GET observées lors du couplage. Il vérifie les quatre appuis et relâchements, le maintien après cinq secondes, le désabonnement et la déconnexion. Un test distinct inspecte le contenu de l’annonce mDNS. Pour lancer ces tests depuis la racine, utiliser `dotnet test tests/RacerSBridge.Tests --filter FullyQualifiedName~ZwiftTests`. La validation dans Zwift avec les palettes physiques reste manuelle.

Les tests unitaires dédiés à Zwift sont dans `tests/RacerSBridge.Tests/ZwiftTests.cs`. Ils couvrent RideOn 0204, les mesures, les réponses GET d’identité, de configuration des palettes et de batterie enregistrées lors du couplage, ainsi que les acquittements SET.

Pour Zwift et MyWhoosh, sélectionner Racer S Virtual. Avec les écritures autorisées, le vélo annonce FC82 avec FTMS et Cycling Power. Les services 0001 et FC82 partagent les caractéristiques 0002, 0003 et 0004. Vérifier la détection des deux annonces dans Rouvy et Zwift.

Pour MyWhoosh, `OpenBikeControlServer.cs` annonce un contrôleur sur `_openbikecontrol._tcp.local` et ouvre un endpoint TCP sur le port 36868. Le nom d’appareil est Racer S Virtual; les métadonnées annoncent le protocole v1, le fabricant Kettler et le modèle Racer S. À la connexion MyWhoosh, le bridge envoie l’état « prêt » puis encode les palettes physiques selon OpenBikeControl : bouton `0x01` pour rapport supérieur, `0x02` pour rapport inférieur, avec un événement appui puis relâchement. L’intégration réseau est active quand **Allow writes** est coché. Elle cohabite avec DIRCON : si MyWhoosh est connecté à OpenBikeControl, ses palettes sont envoyées par ce canal; sinon les relais Zwift/Rouvy existants restent utilisés. Vérifier dans MyWhoosh que Racer S Virtual est découvert via LAN, puis confirmer séparément la montée et la descente de rapport et les lignes de connexion/appuis dans le journal.

Les tests MyWhoosh dédiés sont dans `tests/RacerSBridge.Tests/MyWhooshTests.cs`. Ils vérifient les champs de l’annonce OpenBikeControl, l’état initial prêt, la correspondance des quatre palettes physiques vers Shift Up/Down, puis les trames d’appui et de relâchement sur TCP. Les exécuter avec `dotnet test tests/RacerSBridge.Tests --filter FullyQualifiedName~MyWhooshTests`. Ces tests vérifient le protocole du bridge; valider aussi le parcours de connexion réel dans MyWhoosh en touchant l’icône OpenBikeControl dans Device Connection et en acceptant la demande.

Après RideOn 0204, Zwift accepte la réponse minimale à GET 000800 avec la version du protocole et les deux blocs de capacités. Les champs d’identité supplémentaires ont provoqué une erreur de décodage. GET 1024 décrit les quatre palettes. GET 771 indique 100 % pour le contrôleur virtuel alimenté en permanence. Après abonnement à 0002, le bridge envoie les appuis et relâchements et répète l’état relâché après cinq secondes d’inactivité.

### Essais manuels avec le Racer S

- Rouvy : changement de braquet par les palettes confirmé.
- MyWhoosh : seule la détection du matériel sur le réseau local a été testée.
- Zwift : seule la détection du matériel a été testée. Les commandes étaient visibles le 28 décembre 2026. Le rapport de 1,68 et la consigne de 85 W observés dans le journal ne valident pas le comportement du vélo en parcours.

Sur MyWhoosh et Zwift, la puissance, la cadence, la résistance et le changement de rapport avec les palettes + et − restent à tester en parcours. Les tests automatisés avec un vélo simulé ne valent pas validation sur le matériel réel.

En cas de déconnexion, vérifier que les mesures périmées et les écritures cessent.

## Nommage du protocole Ride Remote

La télécommande DIRCON expose aussi le service Device Information `180A` du vélo. Les lectures du fabricant, modèle, numéro de série, version matérielle, version firmware et version logicielle sont reprises directement depuis `TrainerIdentity`. Ne pas remplacer ces champs par des valeurs fixes dans la réponse de la télécommande.

Le code qui encode et décode les messages Ride Remote (handshake, commandes de l’entraîneur, mesures et informations d’équipement) est nommé RideRemoteMessages. Ne pas le nommer VirtualShifting : ce nom réduit à tort son rôle au changement virtuel de vitesses et le rattache trop fortement au Racer S. RideRemoteProtocol reste responsable des boutons et des échanges DIRCON Ride Remote.
