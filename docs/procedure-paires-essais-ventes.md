# Procédure : générer les paires de signature « essais » et « ventes » (OPALE3D)

Procédure à suivre **par Jérôme, sur son poste**. Elle ne contient aucune valeur secrète : les
emplacements entre chevrons (`<...>`) sont à remplir au moment de l'exécution et **ne doivent pas
être recopiés dans un dépôt, un ticket ou une conversation**, sauf mention contraire.

Deux paires ECDSA P-256 signent les licences OPALE3D (produit 1116) :

| Paire | Usage | Où vit la clé privée |
|-------|-------|----------------------|
| **essais** | clés visualiseur et d'essai | fichier local protégé (KeyGenerator), copiée ensuite dans le serveur de licences selon sa procédure |
| **ventes** | clés vendues après paiement | **Azure Key Vault**, clé **non exportable** : la clé privée ne sort jamais du coffre |

À la fin, seules les **deux clés publiques** (et leurs empreintes) sont transmises. Jamais une clé
privée, un fichier de sauvegarde ni une phrase de passe.

---

## 1. Paire « essais » avec le KeyGenerator

1. Compiler et lancer le KeyGenerator (`LicenceManager.KeyGenerator`, Windows).
2. En haut, **Paire utilisée : Essais (visualiseur et essais)**. Le statut doit afficher
   « Aucune paire Essais (visualiseur et essais) chargée. » (si une paire essais existe déjà sur ce
   poste, elle est chargée : ne pas en générer une nouvelle sans raison, cela invaliderait les clés
   déjà émises).
3. **Générer une nouvelle paire...** : accepter le nom proposé
   (`licence-signing-key-essais.json`, dossier de l'outil). Ce fichier de travail est chiffré par
   Windows (DPAPI) pour votre seul compte sur ce poste.
4. L'outil enchaîne sur **Exporter une sauvegarde...** : enregistrer
   `licence-signing-key-essais.backup.json` **hors de ce poste** (clé USB chiffrée, coffre
   documentaire...) et choisir une **phrase de passe longue** (12 caractères au minimum, une phrase
   de plusieurs mots de préférence).
   - Conserver la phrase de passe **à part** de la sauvegarde (gestionnaire de mots de passe).
   - Sans cette sauvegarde, la perte du poste empêcherait d'émettre de nouvelles clés d'essai.
5. Dans « Intégration : clé publique », **Copier la clé publique** (88 caractères Base64) et noter
   l'**empreinte** affichée dans le statut (16 caractères hexadécimaux).

Vérification rapide : onglet « Générer une clé », générer une clé de test pour le produit 1116 ;
l'auto-contrôle doit afficher « Signature OK ».

---

## 2. Paire « ventes » dans Azure Key Vault

### 2.1. Sélectionner l'abonnement (obligatoire avant toute commande `az`)

Le compte a plusieurs abonnements et l'abonnement par défaut de l'`az` CLI peut changer entre deux
commandes. **Épingler `--subscription <ID-ABONNEMENT>` sur chaque commande** ci-dessous, et
vérifier le contexte juste avant :

```powershell
az login
az account set --subscription <ID-ABONNEMENT>
az account show --subscription <ID-ABONNEMENT> --output table
```

Contrôler le nom de l'abonnement affiché, puis le groupe de ressources cible `<GROUPE-RESSOURCES>`.

### 2.2. Coffre (si aucun coffre n'existe encore pour le serveur de licences)

Coffre en mode **RBAC Azure** (pas de stratégies d'accès) avec protection contre la purge :

```powershell
az keyvault create --name <NOM-COFFRE> --resource-group <GROUPE-RESSOURCES> --location <REGION> `
  --enable-rbac-authorization true --enable-purge-protection true --subscription <ID-ABONNEMENT>
```

- La protection contre la purge est **définitive** une fois activée : une clé supprimée reste
  récupérable pendant la période de rétention et ne peut pas être purgée avant.
- Coffre **Standard** : clé logicielle (`--kty EC`). Coffre **Premium** : clé protégée par HSM
  (`--kty EC-HSM`, à préférer si le coût est acceptable). Les deux conviennent à la bibliothèque.

Pour créer la clé, votre compte a besoin temporairement du rôle **Key Vault Crypto Officer** sur
le coffre (le rôle Owner de l'abonnement ne donne pas accès aux clés en mode RBAC) :

```powershell
az role assignment create --role "Key Vault Crypto Officer" --assignee <VOTRE-UPN-OU-OBJECT-ID> `
  --scope "/subscriptions/<ID-ABONNEMENT>/resourceGroups/<GROUPE-RESSOURCES>/providers/Microsoft.KeyVault/vaults/<NOM-COFFRE>" `
  --subscription <ID-ABONNEMENT>
```

### 2.3. Créer la clé « ventes » : EC P-256, sign/verify, non exportable

```powershell
az keyvault key create --vault-name <NOM-COFFRE> --name <NOM-CLE-VENTES> `
  --kty EC --curve P-256 --ops sign verify --exportable false --subscription <ID-ABONNEMENT>
```

(`--kty EC-HSM` à la place de `EC` pour un coffre Premium.) Ne pas définir de stratégie de
libération (`--policy`) : la clé doit rester non exportable.

Vérifier :

```powershell
az keyvault key show --vault-name <NOM-COFFRE> --name <NOM-CLE-VENTES> --subscription <ID-ABONNEMENT> `
  --query "{kty: key.kty, crv: key.crv, ops: key.keyOps, exportable: attributes.exportable, enabled: attributes.enabled}"
```

Attendu : `kty` = `EC` (ou `EC-HSM`), `crv` = `P-256`, `ops` contient `sign`, `exportable` =
`false` (ou absent), `enabled` = `true`.

### 2.4. Droits minimaux pour le serveur de licences

L'identité managée du serveur (étape 5) reçoit **uniquement** le rôle **Key Vault Crypto User**,
**sur la clé** (pas sur le coffre entier, ni sur l'abonnement). Rien d'autre : pas de rôle
Officer, Administrator ou Secrets. À faire quand l'identité du serveur existe :

```powershell
az role assignment create --role "Key Vault Crypto User" `
  --assignee-object-id <OBJECT-ID-IDENTITE-SERVEUR> --assignee-principal-type ServicePrincipal `
  --scope "/subscriptions/<ID-ABONNEMENT>/resourceGroups/<GROUPE-RESSOURCES>/providers/Microsoft.KeyVault/vaults/<NOM-COFFRE>/keys/<NOM-CLE-VENTES>" `
  --subscription <ID-ABONNEMENT>
```

Une fois la clé créée, retirer votre rôle temporaire **Key Vault Crypto Officer** si vous n'en avez
plus l'usage (`az role assignment delete` avec le même `--role`, `--assignee`, `--scope` et
`--subscription`).

### 2.5. Récupérer la clé publique X‖Y en Base64

La sortie de `az keyvault key show` ne contient que la partie **publique** de la clé (coordonnées
X et Y) : aucun secret.

```powershell
az keyvault key show --vault-name <NOM-COFFRE> --name <NOM-CLE-VENTES> --subscription <ID-ABONNEMENT> `
  --output json > "$env:TEMP\cle-ventes-publique.json"
# depuis la racine du dépôt JBOpale.LicenceManager :
dotnet run --project LicenceManager.AzureKeyVault.Tool -- --jwk "$env:TEMP\cle-ventes-publique.json"
```

L'outil (dépôt JBOpale.LicenceManager, sans connexion à Azure) vérifie que la clé est EC P-256,
activée, non exportable et autorise `sign`, puis affiche :

```
Cle publique (Base64, X puis Y) : <88 caractères>
Empreinte : <16 caractères hexadécimaux>
```

C'est le format attendu par `LicenceValidator` (.NET) et `licmgr::LicenceValidator::Configure`
(C++, DLL OPALE3D). Le serveur de licences affichera la même valeur (`KeyVaultLicenceSigner.PublicKey`)
au démarrage : les deux doivent concorder.

---

## 3. Transmettre les clés publiques à la session maître

Transmettre **uniquement** :

- clé publique **essais** (Base64, 88 caractères) et son empreinte ;
- clé publique **ventes** (Base64, 88 caractères) et son empreinte ;
- la confirmation que la clé ventes est `EC`/`EC-HSM` P-256 et non exportable (sortie de la
  vérification 2.3, sans le nom du coffre si vous préférez).

Ne jamais transmettre : la sauvegarde `*.backup.json`, le fichier de travail, la phrase de passe,
un jeton ou un identifiant de connexion Azure. Le fichier `%TEMP%\cle-ventes-publique.json` peut être
supprimé une fois la clé publique recopiée.
