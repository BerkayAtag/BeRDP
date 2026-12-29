# BeRDP API

- Yayın adresi: `https://berdp.example.test/api`
- Sunucunun kendisinde: `http://127.0.0.1:5001`. Başka bilgisayardan gelen HTTP isteği `400` ile reddedilir.
- Geliştirme ortamında Swagger: `http://localhost:5001/swagger`. Kurulu sunucuda kapalıdır.

## Oturum

Korunan her istek girişte alınan anahtarı taşır:

```http
Authorization: Bearer {token}
```

- Anahtar varsayılan olarak 480 dakika geçerlidir (`Jwt:ExpiresMinutes`).
- Hesabın durumu, konsol yetkisi ve AD grupları **her istekte** yeniden okunur. Hesabı kapatmak, silmek veya grubundan çıkarmak bir sonraki istekte geçerlidir. AD'ye ulaşılamazsa domain kullanıcısının isteği `503` ile reddedilir; oturum bitmez, AD dönünce aynı anahtar yine geçerlidir.
- Parola değişikliği, AD ayarının kaydedilmesi ve hesabın silinmesi eski anahtarları geçersiz kılar.

Hata yanıtları `message` alanında Türkçe açıklama taşır. Programın ayırt etmesi gereken durumlarda ayrıca `code` bulunur:

| HTTP | `code` | Anlamı |
|---|---|---|
| 400 | `wrong_password` | RDP için yazılan domain parolası doğrulanamadı |
| 401 | `session_expired` | Anahtar geçersiz, iptal edilmiş veya süresi dolmuş |
| 401 | `kerberos_required` | Windows ile girişte Kerberos dışında bir yöntem kullanıldı |
| 403 | `no_access` | Kimlik doğru, ama BeRDP'de yetki yok |
| 403 | `admin_required` | İşlem yönetici yetkisi ister |
| 429 | `too_many_attempts` | Çok fazla yanlış parola; açıklama bekleme süresini söyler |
| 503 | `sso_disabled` | Windows ile giriş veya Active Directory bu sunucuda kapalı |
| 503 | `directory_unavailable` | AD'ye ulaşılamıyor |

1 MB'tan büyük istek gövdesi `413` ile reddedilir.

## Giriş

### `GET /login/options`

Anonimdir. `{ "windowsSso": true }` döner. SSO açık olsa bile Active Directory kapalıysa değer `false` olur.

### `POST /login`

```json
{ "username": "EXAMPLE\\user01", "password": "..." }
```

Kullanıcı adı `user01`, `EXAMPLE\user01`, `example.test\user01`, `user01@example.test` veya `user01@EXAMPLE` biçiminde yazılabilir. Yerel bir hesabın adı tam olarak yazıldıysa yerel hesap denetlenir. Diğer durumlarda önce AD'ye, ardından eşleşen yerel hesaba bakılır.

- Yanlış parola, bilinmeyen kullanıcı ve yabancı domain aynı `401` yanıtını alır.
- Bir hesap için aynı adresten beş, bütün adreslerden toplam 25 yanlış parola 15 dakikalık bekleme (`429`) başlatır. Ayrıca bir adresten dakikada en fazla 60 giriş isteği kabul edilir (`Security:LoginRateLimitPerMinute`, 10–600).
- Konsolda kayıtlı olmayan domain kullanıcısı, üyesi olduğu gruba makine veya yönetici yetkisi verilmişse ilk girişte kaydedilir. Verilmemişse `403 no_access` alır ve kaydı oluşmaz.
- Konsol yetkisi olmayan kullanıcı da anahtar alır, masaüstü uygulaması bununla çalışır.

```json
{
  "userId": "guid",
  "username": "example.test\\user01",
  "displayName": "Örnek Kullanıcı",
  "isAdmin": false,
  "isActiveDirectoryUser": true,
  "rdpUsername": "user01@example.test",
  "token": "jwt",
  "lastLoginAtUtc": "2026-12-29T09:00:00Z",
  "canAccessAdminConsole": false,
  "consoleRole": "Standard"
}
```

### `POST /login/windows`

Gövdesi yoktur. `Authorization: Negotiate <bilet>` başlığındaki tek Kerberos biletiyle giriş yapar ve `POST /login` ile aynı yanıtı döner. Kullanıcı Windows güvenlik kimliğiyle (SID) bulunur. NTLM kabul edilmez. Bilet yoksa Negotiate isteyen bir `401` döner. Windows kimliği yalnız bu adreste kabul edilir ve bağlantıda saklanmaz, bu yüzden proxy'nin bağlantıları paylaşması kimlikleri karıştırmaz. Tarayıcılar isteği `credentials: "include"` ile göndermelidir.

### `POST /account/password`

Yerel hesabın kendi parolasını değiştirir: `{ "currentPassword": "...", "newPassword": "..." }`. Yeni parola en az 14 karakter, UTF-8 olarak en fazla 72 byte olmalıdır. Domain parolası burada değiştirilemez.

## RDP girişi

Bu uçlar yalnız giriş yapmış kullanıcının kendi hesabı hakkında yanıt verir.

| Uç | Yanıt |
|---|---|
| `GET /account/rdp-sign-in` | `{ "username", "passwordVersion", "sid" }`. `passwordVersion`, domain parolası değişince değişir. Yerel hesapta üç alan da `null` olur. |
| `POST /account/rdp-sign-in/verify` | Gövde `{ "password": "..." }`. Doğruysa `204`, yanlışsa `400 wrong_password`. Parola AD'ye karşı denetlenir ve saklanmaz. Girişle aynı deneme sınırı geçerlidir. |

## Makineler

### `GET /machines`

Kullanıcıya veya gruplarına atanmış makineleri döner. Konsol yetkisi olan kişi bütün envanteri görür, `assignedOnly=true` ile yalnız kendisine atanmış olanları alır. Parametreler: `search`, `skip`, `take` (varsayılan 500, en fazla 2000), `assignedOnly`.

| Alan | Anlamı |
|---|---|
| `name`, `ipAddress`, `rdpHostName`, `rdpPort` | Makine adı ve adresi. `rdpHostName` tam DNS adıdır, yalnız IP ile kayıtlıysa `null` olur. |
| `isOnline` | BeRDP sunucusunun makinenin RDP portuna erişebildiği. Kullanıcının ağını göstermez. |
| `canOpenInBrowser` | Bu kullanıcının makineyi tarayıcıda açabildiği |
| `assignedUserCount`, `assignedAdGroupCount`, `assignedUserDisplayNames`, `assignedUsernames`, `assignedAdGroups` | Atamalar. Konsol yetkisi olmayan kullanıcıya boş gönderilir. |

### `GET /machines/{id}`

Bağlantıdan hemen önce güncel atamayı ve adresi döner. Atama kaldırıldıysa yönetici için de `404` olur. Yanıt önbelleğe alınmaz.

### `POST /machines` ve `PUT /machines/{id}` (yönetici)

```json
{
  "address": "pc-1001",
  "name": "Muhasebe 1",
  "rdpPort": 3389,
  "entitledUserIds": ["guid"],
  "entitledAdGroups": [{ "groupName": "vdi-finance", "domainName": "example.test" }]
}
```

- `address` bilgisayar adı veya IP adresidir, diğerini sunucu DNS'ten bulur. Noktasız ada AD domain'i eklenir. DNS'te bulunamayan ad `400`, başka bir makineye kayıtlı adres `409` alır.
- `name` boşsa bilgisayar adı kullanılır.
- Kullanıcı ve grup listeleri eskilerinin tamamının yerine geçer. Boş liste bütün atamaları kaldırır.
- İki değeri de bilen eski programlar `address` yerine `ipAddress` ve `rdpHostName` gönderebilir.

### Diğer makine uçları

| Uç | Kim | Açıklama |
|---|---|---|
| `GET /admin/machines` | Yönetici | Sayfalı liste: `search`, `page`, `pageSize` (20–500) |
| `GET /admin/machines/{id}` | Yönetici | Makine ile `entitledUsers` ve `entitledAdGroups` |
| `DELETE /machines/{id}` | Yönetici | `204` |
| `POST /machines/{id}/browser-session` | Makine atanmış domain kullanıcısı | `{ "launchUrl", "expiresInSeconds": 60 }` |

`launchUrl`, Guacamole için imzalı ve şifreli, tek makineye açılan bir bilettir. BeRDP anahtarı veya Windows parolası içermez, yine de günlüğe yazmayın ve paylaşmayın. 60 saniye yeni bir bağlantı açmak içindir, açık oturumun süresi değildir. Atama yoksa `404`, yerel hesapta `403`, Guacamole ayarlı değilse `503` döner.

## Kullanıcılar (yönetici)

| Uç | Açıklama |
|---|---|
| `GET /users` | `search`, `source` (`all`, `ad`, `local`), `skip`, `take` |
| `GET /admin/users` | Sayfalı liste: `search`, `source`, `page`, `pageSize` (10–500) |
| `POST /users` | Yerel hesap: `username`, `password`, `displayName`, `isAdmin`. Ad 3–64 karakterdir ve yalnız harf, rakam, nokta, tire, alt çizgi içerir. Parola en az 14 karakter, en fazla 72 byte'tır. |
| `POST /users/ad` | Domain kullanıcısını ekler veya bilgilerini yeniler: `samAccountName`, `displayName`, `domainName`, `userPrincipalName`, `sid`, `isAdmin`. `sid` değerini `GET /ad/users` verir; kullanıcının adı değişse de aynı kalır. |
| `PUT /users/{id}/role` | `{ "isAdmin": true, "canAccessAdminConsole": true }`. Yalnız `canAccessAdminConsole` açıksa kişi konsolu değiştirmeden görür. |
| `DELETE /users/{id}` | Kişinin makine atamalarını da kaldırır. |

Son yerel yönetici silinemez ve yetkisi kaldırılamaz. Yönetici kendi hesabını silemez. Eski bir hesaba ait kullanıcı adı başka bir kişiye verilmişse `409` döner, önce eski kaydı silin.

## Atamalar (yönetici)

| Uç | Açıklama |
|---|---|
| `GET /assignments` | `userId`, `search`, `skip`, `take` |
| `GET /admin/assignments` | Sayfalı liste: `userId`, `search`, `page`, `pageSize` (20–500) |
| `POST /assign-machine`, `DELETE /unassign-machine` | `{ "userId", "machineId" }` |
| `POST /assign-machines`, `POST /unassign-machines` | `{ "userId", "machineIds": [] }`, en fazla 5000 makine |

## Active Directory (yönetici)

| Uç | Açıklama |
|---|---|
| `GET /ad/config` | Ayarlar. `isDetected`, sunucunun kendi domain'inin kendiliğinden kullanıldığını söyler. Parola dönmez, yalnız `hasBindPassword`. |
| `PUT /ad/config` | Ayarları kaydeder ve domain kullanıcılarının açık oturumlarını sonlandırır |
| `POST /ad/test` | Aynı gövdeyle bağlantıyı dener, kaydetmez |
| `GET /ad/users`, `GET /ad/groups` | `query` (en az 2 karakter), `limit` (1–200) |
| `GET /admin/access-groups` | Üyeleri yönetici sayılan AD grupları |
| `POST /admin/access-groups` | `{ "groupName", "domainName" }` |
| `DELETE /admin/access-groups/{id}` | `204` |

```json
{
  "enabled": true,
  "domainName": "example.test",
  "ldapContainer": "OU=Kullanicilar,DC=example,DC=test",
  "useMachineCredentials": false,
  "bindUsername": "EXAMPLE\\svc-berdp",
  "bindPassword": null
}
```

`bindPassword: null` kayıtlı parolayı korur. Domain, LDAP sunucusu veya bağlantı kullanıcısı değişirse parola yeniden yazılmalıdır; böylece kayıtlı parola başka bir sunucuya gönderilmez. `ldapContainer` boş bırakılabilir, bir OU yazılabilir veya belirli bir denetleyici için `LDAP://dc01.example.test/OU=...,DC=example,DC=test` biçimini alır. Kullanıcı araması bununla sınırlanır, gruplar bütün domain'de aranır. Gruplar yalnız domain ve `sAMAccountName` ile eşleşir.

## Diğer

| Uç | Açıklama |
|---|---|
| `GET /health` | Anonimdir. Veritabanına erişiliyorsa `{ "status": "ok" }` |
| `GET /download/client-setup` | Anonimdir. Sunucuyla gelen istemci kurulum dosyası |
| SignalR `/hubs/assignments` | Atama değişince `AssignmentsChanged` olayı. Anahtar yalnız başlıkta kabul edilir, süresi dolunca bağlantı kapanır. |

## Güvenlik notları

- Yerel parolalar bcrypt ile saklanır. AD bağlantı parolası Data Protection ile şifrelenir; veritabanını yedeklerken `DataProtectionKeys` dizinini de yedekleyin.
- İstemci adresi `X-Forwarded-For` başlığından yalnız aynı sunucudaki proxy için ve yalnız son değerden alınır.
- `Security:AllowedIpAddresses` doluysa yalnız listedeki istemci adresleri yanıt alır.
- Tarayıcıdan yalnız HTTPS adresleri ve sunucunun kendisi kabul edilir (`Cors:AllowedOrigins`). Listedeki uzak `http://` adresleri yok sayılır ve günlüğe uyarı yazılır.
- Girişler ve giriş yapmış kişilerin `GET` dışındaki istekleri olay günlüğüne hesap adı, adres, işlem ve sonuç olarak yazılır. İçerik yazılmaz.
