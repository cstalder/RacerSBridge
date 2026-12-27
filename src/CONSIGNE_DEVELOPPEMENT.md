# Passerelle Racer S → Rouvy et Zwift

## Objectif

Raccorder le Kettler Racer S au simulateur Windows. Le vélo virtuel doit rester sélectionnable dans **Smart trainer** dans Rouvy sur le même PC, afficher les watts et la cadence du Racer S et faire varier l’effort quand Rouvy envoie une pente. Tester ensuite la même chaîne avec Zwift.

## Point de départ

La première validation avec des mesures simulées a confirmé la découverte du home trainer virtuel via mDNS et DIRCON.

- `LocalTrainerDiscovery.cs` publie l’annonce mDNS.
- `DirconSimulator.cs` gère les échanges FTMS via DIRCON. Préserver la prise en charge du suffixe d’abonnement `01 01` envoyé par Rouvy.
- Le démarrage ouvre la fenêtre de connexion. Les écritures sont autorisées par défaut.

## Réutiliser BleBridge.NET

Brancher le simulateur sur le pilote Bluetooth existant. Utiliser `src/BleBridge.NET/BLEGattService/KETTLERService.cs` pour lire `CurrentPowerAsync()` et `RPMAsync()`. Activer les écritures avec `SecuredCommandKettlerAsync(EnableWriteOperations)`, puis passer les watts cibles à `SetPowerAsync()`. Utiliser le fournisseur BLE existant pour découvrir et ouvrir la console. Le sample `samples/KettlerRacerS/MainViewModel.cs` donne un exemple de la séquence d’initialisation.

Garder la connexion BLE dans BleBridge.NET et la conversion des trames DIRCON/FTMS dans le simulateur. Vérifier le résultat de l’initialisation et la réaction du vélo à une consigne avant de brancher la pente.

## Développement

1. **Identifier la console.** Détecter le Racer S et vérifier qu’il expose le service propriétaire Kettler BLE de la famille `638A…`. Si le service est absent, relever les services exposés et vérifier la compatibilité du pilote BleBridge.NET avec cette console.
2. **Récupérer les mesures réelles.** Lire la puissance mesurée (`638A1003…`) et la cadence (`638A1002…`) par notification si disponible, sinon par lecture. Publier ces mesures dans FTMS Indoor Bike Data (`2AD2`). En cas de perte de liaison, signaler l’état et cesser de publier les anciennes mesures. Garder la consigne et la puissance mesurée distinctes.
3. **Valider une consigne manuelle.** Utiliser le pilote Kettler de BleBridge.NET pour activer les écritures, puis envoyer la consigne avec `SetPowerAsync()`. Vérifier à faible puissance que la console accepte la consigne et que la résistance évolue.
4. **Appliquer la puissance cible de ROUVY.** Appliquer la consigne en watts de ROUVY si elle est présente. En simulation, calculer la cible à partir de la pente et du rapport.
5. **Journaliser les échanges.** Afficher les changements de connexion, les abonnements DIRCON, la pente reçue, les watts calculés et le résultat des écritures BLE. Garder la découverte et l’appairage Rouvy opérationnels pendant l’intégration.

## Mode Racer S

Le sample utilise le fournisseur BLE InfoStaDev de BleBridge.NET, comme KettlerRacerIAWithLib. Allumer le Racer S avant de connecter le wrapper. Avec les écritures autorisées, le wrapper applique la cible du parcours dès que la pente et le rapport sont connus. Il utilise provisoirement 30 W si la pente arrive avant le rapport.

```powershell
dotnet run
```

Sélectionner le vélo Bluetooth dans la fenêtre et cliquer sur **Connecter**. Dans Rouvy sur le même PC, sélectionner **Racer S Virtual** dans **Smart trainer**. La console du simulateur journalise les pentes, les watts cibles et les écritures.

La passerelle estime la vitesse à partir de la cadence pour la télémétrie, sur la base de 18 km/h à 85 tr/min. La cible reste entre 25 et 600 W et la commande varie au maximum de 20 W par mise à jour. En parcours, la cible brute vaut 25 W + 65 × max(0, rapport − 0,75) + 20 × pente (%).

Chaque notification de bouton est journalisée. La case **Autoriser les écritures** est cochée par défaut pour appliquer les consignes au vélo et envoyer les touches à Rouvy. La décocher avant de se connecter pour utiliser le mode lecture seule.

## Validation

- Avec le Racer S, les watts et la cadence affichés dans Rouvy varient quand on pédale et correspondent aux mesures du vélo.
- Sur un parcours, une pente reçue entraîne une mise à jour de la consigne et un changement d’effort perceptible. En cas de déconnexion, les mesures périmées et les écritures cessent.
- Dans Zwift sur le même PC, tester d’abord **Source de puissance**, puis **Résistance**. Consigner le résultat indépendamment du test Rouvy.
