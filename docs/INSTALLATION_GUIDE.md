# BeRDP 1.9.0 kurulum ve işletim

Kurulum beş adımdır:

1. [Sunucuyu kurun](#sunucu).
2. Aynı sunucudaki bir TLS reverse proxy ile [HTTPS üzerinden yayınlayın](#https-yayını).
3. Konsolda makineleri ekleyin ve bağlanacak kişileri veya Active Directory (AD) gruplarını seçin.
4. [Masaüstü uygulamasını](#masaüstü-uygulaması) kullanıcı bilgisayarlarına dağıtın.
5. RDP'de parolanın hiç sorulmamasını istiyorsanız [Grup İlkesi ayarını](#sorusuz-rdp-girişi-ve-gpo) yapın.

1.8.0 veya daha eski bir sürümden geliyorsanız önce [yükseltme bölümünü](#yükseltme-ve-geri-dönüş) okuyun.

## Ön koşullar

| Ne | Gereken |
|---|---|
| Sunucu | x64 Windows Server 2019 veya üstü (Windows 10 1809 / Windows 11 de olur) ve yönetici yetkisi. Windows hesabıyla giriş için sunucu AD domain'ine üye olmalıdır. |
| Adres | Sunucuyu gösteren bir DNS adı ve kullanıcı bilgisayarlarının güvendiği bir TLS sertifikası. Bu belgede örnek ad `berdp.example.test`'tir. |
| Kullanıcı bilgisayarları | x64 Windows 10 1809 veya üstü. |
| Hedef makineler | Uzak Masaüstü ve NLA açık, kullanıcı makinenin "Remote Desktop Users" grubunda. BeRDP ajanı gerekmez. |

Paketler .NET 10'u içinde taşır, ayrıca kurmak gerekmez.

## Sunucu

`BeRDP.Server.Setup.exe` dosyasını çift tıklayın. Sihirbaz yalnız ilk yönetici hesabının adını ve parolasını (en az 14 karakter) sorar. Parola komut satırına, kurulum günlüğüne veya dosyaya yazılmaz. Sunucuda bir BeRDP veritabanı varsa bu sayfa atlanır ve hesaplar korunur. Kurulum bitince konsol `http://localhost:5173` adresinde açılır.

Sessiz kurulum:

```powershell
.\BeRDP.Server.Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="$env:TEMP\BeRDP-Server.log"
```

Sessiz kurulum yönetici hesabı oluşturmaz, bunu [komut satırından](Admin-Credentials.md) yapın. Varsayılan hesap veya parola yoktur.

Kurulumun oluşturdukları:

| Servis | Dinlediği adres | Çalıştığı hesap |
|---|---|---|
| `BeRdpBackend` (API) | `127.0.0.1:5001` | LocalSystem |
| `BeRdpAdminConsole` (konsol) | `127.0.0.1:5173` | `NT AUTHORITY\LocalService` |

| Yer | İçerik |
|---|---|
| `C:\Program Files\BeRDP\Server` | Programlar ve ayar dosyaları (`appsettings.json`) |
| `C:\ProgramData\BeRDP` | Veritabanı (`berdp.db`), koruma anahtarları (`DataProtectionKeys`) ve kurulum günlükleri |

- Servisler yalnız loopback dinler. Kurulum güvenlik duvarında port açmaz, eski BeRDP sürümlerinin açtığı HTTP kurallarını kaldırır.
- Servise sizin verdiğiniz hesap yükseltmede korunur. API servisini en az yetkili bir hesaba (örneğin gMSA) geçirebilirsiniz; bu durumda veri dizini ve DPAPI anahtar erişimini doğrulayın ve [SPN'i](#ad-ve-spn) o hesaba ekleyin.
- API dizinine ve `C:\ProgramData\BeRDP` dizinine yalnız SYSTEM, yerel Administrators ve API servisinin hesabı erişebilir. Başka bir veri dizini seçerseniz yalnız BeRDP'ye ayrılmış bir dizin kullanın, ortak klasör veya sürücü kökü seçmeyin.

## HTTPS yayını

Kullanıcılar sunucuya yalnız HTTPS ile bağlanır. TLS'i aynı sunucuda çalışan bir reverse proxy sağlar:

| Dış adres | Yerel hedef |
|---|---|
| `https://berdp.example.test/api/*` | `http://127.0.0.1:5001/*` (`/api` öneki kaldırılır) |
| `https://berdp.example.test/*` | `http://127.0.0.1:5173/*` |

Konsol bu düzende API'yi kendiliğinden bulur. `AdminConsole:BackendBaseUrl` veya CORS ayarı yapmanız gerekmez.

### Caddy ile

Aşağıdaki `Caddyfile` BeRDP'nin kurulumdaki ayarlarıyla [denendi](VALIDATION.md):

```
berdp.example.test {
    tls C:/Sertifikalar/berdp.crt C:/Sertifikalar/berdp.key
    handle_path /api/* {
        reverse_proxy 127.0.0.1:5001
    }
    handle {
        reverse_proxy 127.0.0.1:5173
    }
}
```

Caddy'yi [Windows servisi olarak](https://caddyserver.com/docs/running#windows-service) çalıştırın ve güvenlik duvarında TCP 443'ü, HTTP'den yönlendirme için de TCP 80'i açın. Özel anahtar dosyasını yalnız yöneticiler ve Caddy servisinin hesabı okuyabilmelidir.

### Başka bir proxy ile

| Proxy'nin yapması gereken | Neden | nginx | IIS (URL Rewrite + ARR) |
|---|---|---|---|
| `/api` önekini kaldırarak iletmek | API bu öneki tanımaz | `location /api/ { proxy_pass http://127.0.0.1:5001/; }` | `api/(.*)` kuralını `http://127.0.0.1:5001/{R:1}` adresine yazmak |
| Özgün `Host` başlığını korumak | Konsol API adresini buradan bulur | `proxy_set_header Host $host;` | [`preserveHostHeader="true"`](https://learn.microsoft.com/iis/extensions/configuring-application-request-routing-arr/arr-as-generic-proxy-in-hotmail-and-skydrive#arr-configuration) |
| `X-Forwarded-For` başlığına istemcinin adresini yazmak | Giriş sınırı, adres listesi ve denetim kaydı gerçek adresi kullanır | `proxy_set_header X-Forwarded-For $remote_addr;` | Başlığın gönderildiğini doğrulamak |
| 64 KB'lık istek başlığına izin vermek | Çok sayıda gruba üye kişilerin Kerberos bileti büyüktür | `large_client_header_buffers 4 72k;` | [`MaxFieldLength` ve `MaxRequestBytes`](https://learn.microsoft.com/troubleshoot/developer/webapps/iis/www-authentication-authorization/http-bad-request-response-kerberos) değerlerini yükseltmek |
| `Authorization` ve `WWW-Authenticate` başlıklarına dokunmamak | Windows hesabıyla giriş | Ek ayar gerekmez | Sitede yalnız Anonymous Authentication açık olmalı |
| WebSocket iletmek | Atama değişikliği uygulamada anında görünür. Çalışmazsa liste düzenli aralıklarla yenilenir. | `Upgrade` ve `Connection` başlıkları, `proxy_http_version 1.1;` | WebSocket Protocol özelliği |

nginx ayarları da denendi, IIS ayarları denenmedi.

- HTTP'den HTTPS'e yönlendirmeyi ve HSTS'yi proxy'de yapın. Caddy yönlendirmeyi kendiliğinden yapar.
- 5001 ve 5173 portlarını ağa açmayın. API, başka bilgisayardan gelen HTTP isteğini zaten reddeder.
- Konsolu ve API'yi ayrı adreslerde yayınlayacaksanız konsolun ayar dosyasında `AdminConsole:BackendBaseUrl` değerine API adresini, API'nin ayar dosyasında `Cors:AllowedOrigins` listesine konsolun HTTPS adresini yazın.
- Sertifika denetimini hiçbir tarafta kapatmayın.

## Windows hesabıyla giriş (SSO)

Sunucu bir AD domain'ine üyeyse SSO kendiliğinden açılır. Sunucu domain'ini bulur, AD'yi kendi makine hesabıyla okur ve girişte yalnız Kerberos kabul eder. Konsolda Ayarlar bölümü "Sunucunun domaini kendiliğinden bulundu" yazar. Başka bir domain veya LDAP hesabı gerekiyorsa aynı bölümden seçebilirsiniz.

Masaüstü uygulaması açılır açılmaz Windows hesabıyla girer. Şu kişiler girebilir:

- konsolda **Kullanıcılar** bölümüne eklenmiş domain kullanıcıları,
- bir makineye atanmış AD gruplarının üyeleri,
- yönetici gruplarının üyeleri.

Grup üyelerini tek tek eklemeniz gerekmez, ilk girişte kaydedilirler. Yetkisi olmayan kişi reddedilir ve kaydı oluşmaz.

### Çalışması için

- İstemcideki sunucu adresi noktalı tam DNS adı olmalıdır. IP adresi, `localhost` ve kısa ad ile Kerberos çalışmaz.
- Kullanıcı bilgisayarı domain'e üye olmalı, kullanıcı domain hesabıyla oturum açmalı ve bir domain denetleyicisine ulaşabilmelidir (şirket ağı veya VPN).
- Konsoldaki "Windows hesabımla giriş yap" düğmesi için BeRDP adresi tarayıcıda yerel intranet bölgesinde veya [`AuthServerAllowlist`](https://learn.microsoft.com/deployedge/microsoft-edge-policies/authserverallowlist) ilkesinde olmalıdır. Masaüstü uygulaması bunu gerektirmez.

Koşullar sağlanmazsa uygulama 20 saniye içinde kullanıcı adı ve parola formuna döner. Kullanıcı adı `ad.soyad`, `DOMAIN\ad.soyad` veya `ad.soyad@example.test` biçiminde yazılabilir.

### Ad ve SPN

| Durum | Yapılacak |
|---|---|
| Sunucunun kendi adıyla yayın (`sunucu01.example.test`) | Bir şey gerekmez |
| Sunucuya işaret eden bir CNAME ile yayın | Bir şey gerekmez, CNAME izlenir |
| Sunucuya işaret eden ayrı bir A kaydı ile yayın | `setspn -S HTTP/berdp.example.test SUNUCU01$` |
| API servisi özel bir hesapla çalışıyor | `setspn -S HTTP/<yayın adı> DOMAIN\servis-hesabı` |

`setspn` komutunu domain'de yetkili bir hesapla çalıştırın.

### Deneme ve sorun giderme

SSO'yu sunucunun kendisinden denemeyin, çünkü Windows aynı bilgisayara yapılan bağlantıda [Kerberos kullanmaz](https://learn.microsoft.com/troubleshoot/developer/webapps/iis/www-authentication-authorization/troubleshoot-kerberos-failures-ie#are-the-client-and-server-installed-on-the-same-computer). Domain'e üye başka bir bilgisayar kullanın.

| Belirti | Neden ve çözüm |
|---|---|
| "Kerberos bileti alınamadı" | Kullanıcı oturumunda `klist get HTTP/berdp.example.test` çalıştırın. Hata veriyorsa domain denetleyicisine erişimi ve SPN'i kontrol edin. |
| "BeRDP'de size açık bir makine yok" | Kişiye veya üyesi olduğu gruba konsolda makine verin. |
| "BeRDP'nin bağlı olduğu domainde bulunamadı veya etkin değil" | Hesap başka bir domainde ya da kapalı. Ayarlar bölümündeki domain'i kontrol edin. |
| "Windows hesabıyla giriş bu sunucuda kapalı" | Sunucu domain'e üye değil, SSO `/SSO=0` ile kapatılmış veya Ayarlar bölümünde Active Directory kapalı. |
| "Şirket dizinine şu anda ulaşılamıyor" | Sunucudan domain denetleyicisine erişimi kontrol edin (DNS, TCP 389). Nedeni Windows Application olay günlüğünde yazar. Açık oturumlar bu sırada kapanmaz. |
| Aynı ileti, olay günlüğünde `authorization groups, an error (5) occurred` | Sunucunun bilgisayar hesabı kişilerin grup üyeliklerini okuyamıyor. Hesabı AD'deki [Windows Authorization Access Group](https://learn.microsoft.com/troubleshoot/windows-server/active-directory/apps-apis-require-access) grubuna ekleyip sunucuyu yeniden başlatın. |
| Yalnız çok sayıda gruba üye kişilerde HTTP 400 veya 431 | Proxy'nin başlık sınırını [tablodaki gibi](#başka-bir-proxy-ile) yükseltin. |

SSO'yu kapatmak için sunucu kurulumunu `/SSO=0` ile çalıştırın veya API ayar dosyasında `WindowsAuthentication:Mode` değerini `Off` yapıp servisi yeniden başlatın.

## Masaüstü uygulaması

`BeRDP.Client.Setup.exe` yalnız sunucu adresini sorar ve adresi aynı sayfada denetler. Toplu dağıtım (Intune, SCCM veya Grup İlkesi başlangıç betiği) için:

```powershell
.\BeRDP.Client.Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS="desktopicon" /BACKENDURL="https://berdp.example.test/api" /LOG="$env:TEMP\BeRDP-Client.log"
```

Kurulum dosyasını ve sizin adresinizi içeren hazır komutu konsolda Ayarlar bölümünden alabilirsiniz.

| Parametre | Anlamı |
|---|---|
| `/BACKENDURL` | Sunucu adresi. İlk sessiz kurulumda zorunludur, yükseltmede eski adres korunur. Uzak adres HTTPS olmalıdır. |
| `/SSO=1` | Windows hesabıyla girişi her zaman dener. Adres noktalı tam DNS adı olmalıdır. |
| `/SSO=0` | Windows hesabıyla girişi kapatır. |
| `/SSO=auto` | Varsayılana döner: domain hesabıyla açılmış Windows oturumunda kendiliğinden dener. |

`/SSO` yazılmazsa önceki seçim korunur. Eski dağıtım komutlarındaki `rdphost` görevini ve `/RDPWARNING=0` parametresini çıkarın, kurulum bunlarla açık bir hata verip durur. İstemci kurulumu Windows'un RDP ilkelerine yazmaz ve gelen RDP bağlantısı açmaz.

## Sorusuz RDP girişi ve GPO

Hiçbir ayar yapmazsanız BeRDP parolayı ilk bağlantıda bir kez sorar, sonraki bağlantılarda kendisi girer. Her bağlantıda şu sırayı izler:

1. Grup İlkesi korumalı kimlik aktarımını zorunlu tutuyorsa girişi Windows yapar (Remote Credential Guard).
2. Grup İlkesi Windows oturumunun bu makineye aktarılmasına izin veriyorsa ve Credential Guard kapalıysa girişi yine Windows yapar.
3. İkisi de yoksa BeRDP parolayı girer. Parola ilk bağlantıda sorulur ve sunucuda AD'ye karşı doğrulanır. AD'de parola değişince yeniden sorulur, eski parola denenmediği için hesap kilitlenmez. BeRDP'ye domain parolasını yazarak giren kişiye o oturumda ayrıca sorulmaz.
4. Kurum ilkesi kayıtlı parolayı yasaklıyorsa veya makinenin yalnız IP adresi biliniyorsa parolayı Windows sorar ve uygulama nedenini yazar.

Bu yüzden makineleri IP adresiyle değil **bilgisayar adıyla** kaydedin.

### İlk soruyu da kaldırmak

Aşağıdaki iki yoldan birini seçin. İlkelerin hepsi *Computer Configuration → Administrative Templates → System → Credentials Delegation* altındadır.

| | [Remote Credential Guard](https://learn.microsoft.com/windows/security/identity-protection/remote-credential-guard) (önerilen) | [Windows oturumunu aktarma](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-admx-credssp#allowdefaultcredentials) |
|---|---|---|
| Hedef makinelerde | **Remote host allows delegation of nonexportable credentials**: Enabled | Ayar gerekmez |
| Kullanıcı bilgisayarlarında | **Restrict delegation of credentials to remote servers**: Enabled ve **Require Remote Credential Guard** | **Allow delegating default credentials**: Enabled, listeye `TERMSRV/*.example.test` |
| Parola makineye gider mi? | Hayır | Evet, [kimlik bilgisinin tamamı gider](https://learn.microsoft.com/windows/win32/secauthn/credssp-group-policy-settings) |
| Credential Guard açık bilgisayarda | Çalışır | Çalışmaz. Credential Guard, uygun domain bilgisayarlarında [Windows 11 22H2'den beri varsayılan olarak açıktır](https://learn.microsoft.com/windows/security/identity-protection/credential-guard/#default-enablement). |
| Sınırları | Yalnız Kerberos ile çalışır. RD Gateway ve Connection Broker üzerinden çalışmaz. İstemci ilkesi bütün RDP bağlantılarını kapsar, bu yüzden desteklemeyen makinelere bağlanılamaz. | Windows'ta oturumu kapatıp açınca geçerli olur. Listeyi kendi domain'inizdeki makinelerle sınırlayın. |

Remote Credential Guard'ı istemci ilkesini açmadan denemek için uygulamada makinenin Ayarlar penceresinden **Parola göndermeden, Windows oturumumla** seçeneğini kullanın. RD Session Host rolü olan sunucularda bu seçenek yalnız o sunucunun yöneticileri için çalışır. Yardım masasının ele geçirilmiş olabilecek bilgisayarlara bağlanması için Microsoft bunun yerine Restricted Admin önerir.

### Otomatik girişi engelleyen ilkeler

| İlke | Etkisi |
|---|---|
| Hedef makinede [Always prompt for password upon connection](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-remotedesktopservices#promptforpassworduponconnection) | Parola girilmiş olsa bile Windows yeniden sorar |
| Kullanıcı bilgisayarında [Do not allow passwords to be saved](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-remotedesktopservices#donotallowpasswordsaving) | BeRDP parolayı giremez, Windows sorar |

BeRDP bu ilkeleri yalnız okur, hiçbirini değiştirmez.

### Windows'un güvenlik sorusu

Nisan 2026 güncellemesinden beri Windows, açılan her `.rdp` dosyası için [güvenlik sorusu gösterir](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/understanding-security-warnings). BeRDP bu soruyu kapatmaz, dosya kullanmadan bağlanır. Yalnız kullanıcı makine ayarlarında aygıt (disk, yazıcı gibi) veya birincil olmayan bir ekran seçerse `.rdp` dosyası gerekir ve Windows her bağlantıda onay ister.

### Parola nerede durur?

| Yer | Ne zaman |
|---|---|
| Kullanıcının Windows Kimlik Bilgileri Yöneticisi, `BeRDP/<sunucu>/<kullanıcı>` kaydı | Kullanıcı "Bu bilgisayarda hatırla" seçtiyse. Makine ayarlarındaki "Parolayı sil" ile silinir. |
| Aynı yerde `TERMSRV/<makine>` kaydı | Yalnız bağlantı süresince. Uzak Masaüstü penceresi veya BeRDP kapanınca silinir. |
| Uygulamanın belleği | "Bu bilgisayarda hatırla" seçilmediyse BeRDP kapanana kadar. |
| BeRDP sunucusu | Hiçbir zaman. Sunucu parolayı AD'ye karşı doğrular ve saklamaz. |

Kullanıcının Windows'a kendi kaydettiği RDP parolalarına dokunulmaz. "Başka hesap gir" ile verilen hesap yalnız o makine için kullanılır ve sunucuya gönderilmez.

## Tarayıcıdan RDP (isteğe bağlı)

Domain kullanıcıları atanmış makineyi konsoldan Apache Guacamole ile tarayıcıda açabilir. Guacamole'u [compose.yaml](../installer/gateway/compose.yaml) ile kurup HTTPS arkasında yayınlayın, API ayar dosyasında `BrowserRdp:Enabled`, `BrowserRdp:BaseUrl` ve Guacamole ile aynı 32 haneli onaltılık `BrowserRdp:JsonSecretKey` değerlerini girin. Bağlantı bileti 60 saniye geçerlidir ve parola içermez, parolayı Guacamole sorar.

## Denetim kaydı ve günlükler

Girişler ve giriş yapmış kişilerin değişiklik istekleri Windows'un **Application** olay günlüğüne `BeRdp.Backend` kaynağıyla yazılır: hangi hesap, hangi adresten, hangi işlem ve sonucu. İstek içerikleri, parolalar ve oturum anahtarları yazılmaz. Başarısız girişte yazılan ad da kaydedilmez, çünkü kullanıcılar bazen bu alana parolasını yazar.

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'BeRdp.Backend' } -MaxEvents 50 |
    Format-List TimeCreated, Message
```

Kurulum günlükleri `C:\ProgramData\BeRDP\Logs\ServiceSetup-*.log` dosyalarındadır.

## Ayar dosyası

`C:\Program Files\BeRDP\Server\Backend\appsettings.json` içindeki başlıca ayarlar:

| Ayar | Varsayılan | Anlamı |
|---|---|---|
| `WindowsAuthentication:Mode` | `Auto` | SSO: `Auto`, `On` veya `Off` |
| `Jwt:ExpiresMinutes` | `480` | Oturum süresi (dakika) |
| `Security:LoginRateLimitPerMinute` | `60` | Bir adresten dakikada kabul edilen giriş isteği (10–600). Çok kişinin aynı adresten çıktığı NAT/VDI ortamında yükseltin. |
| `Security:AllowedIpAddresses` | boş | Doluysa yalnız bu istemci adresleri kabul edilir. Tam IP adresi yazılır, aralık desteklenmez. |
| `Cors:AllowedOrigins` | yalnız bu sunucu | Konsol API'den farklı bir adresteyse konsolun HTTPS adresi |

Değişiklikten sonra servisi `Restart-Service BeRdpBackend` ile yeniden başlatın.

Parola tahminine karşı ayrıca iki sabit sınır vardır. Bir hesap için aynı adresten beş yanlış parola o adresi, bütün adreslerden toplam 25 yanlış parola ise hesabın tamamını BeRDP'de 15 dakika durdurur.

## Yükseltme ve geri dönüş

### 1. Yedek alın

```powershell
Stop-Service BeRdpBackend, BeRdpAdminConsole
$yedek = "D:\Yedek\BeRDP-$(Get-Date -Format yyyyMMdd-HHmm)"
New-Item -ItemType Directory $yedek | Out-Null
Copy-Item 'C:\ProgramData\BeRDP' "$yedek\Veri" -Recurse
Copy-Item 'C:\Program Files\BeRDP\Server\Backend\appsettings.json' "$yedek\Backend-appsettings.json"
Copy-Item 'C:\Program Files\BeRDP\Server\AdminConsole\appsettings.json' "$yedek\AdminConsole-appsettings.json"
```

Yedek JWT ve AD anahtarlarını içerir, erişimi kısıtlı bir yerde tutun.

Verileri başka bir sunucuya taşırsanız kayıtlı AD bağlantı parolası orada okunamaz, çünkü Windows onu eski sunucuya bağlı olarak şifreler. Yerel yönetici hesabıyla konsola girip **Ayarlar** sayfasında parolayı yeniden yazın. BeRDP dizine sunucunun kendi hesabıyla bağlanıyorsa buna gerek yoktur. Taşımayı önce pilotta deneyin.

### 2. Önce sunucuyu, sonra istemcileri kurun

Kurulum hesapları, atamaları, ayarları ve sunucu adresini korur. Ayar dosyasının önceki hali `appsettings.json.setup-*.bak` adıyla yanında kalır.

1.8.0'dan geçerken değişenler:

| Konu | 1.9.0'da |
|---|---|
| Windows hesabıyla giriş | Domain'e üye sunucuda kendiliğinden açılır, 1.8.0 `/SSO=0` ile kurulmuş olsa bile. İstemiyorsanız 1.9.0'ı da `/SSO=0` ile kurun. Active Directory 1.8.0 konsolunda kapalı olarak kaydedilmişse kapalı kalır, SSO da açılmaz; Ayarlar bölümünde açın. |
| `Security:AllowedIpAddresses` | Proxy'nin değil kullanıcının adresini denetler. Listede yalnız `127.0.0.1` varsa kullanıcıların adreslerini ekleyin veya listeyi boşaltın, yoksa kimse giremez. |
| Proxy | `X-Forwarded-For` göndermeli ve [tablodaki](#başka-bir-proxy-ile) diğer koşulları sağlamalıdır. |
| Konsol servisi | LocalSystem yerine LocalService hesabıyla çalışır. |
| Şifresiz adresler | `Cors:AllowedOrigins` listesindeki uzak `http://` adresleri kaldırılır. |
| AD grupları | Grup yalnız domain'i ve `sAMAccountName` değeriyle eşleşir. Konsoldaki aramadan seçilmiş gruplar etkilenmez. Adı elle yazılmış bir grup eşleşmiyorsa aramadan yeniden ekleyin. |
| RDP parolası | 1.8.0 parolayı hiç saklamıyordu. 1.9.0 ilk bağlantıda sorar ve [Windows'ta saklar](#parola-nerede-durur). İstemeyen kullanıcı "Bu bilgisayarda hatırla" seçimini kaldırır veya makine ayarlarında "Her seferinde Windows sorsun" seçer. |
| Aygıt ayarları | Aygıt seçilmemiş makinelerde Windows'un Uzak Masaüstü ayarları geçerlidir. |

### 3. Kontrol edin

Konsola girin, domain'e üye bir bilgisayardan uygulamayı açıp bir makineye bağlanın. Çok eski kurulumlardaki demo hesapları için [kurtarma rehberine](Admin-Credentials.md) bakın.

### Geri dönüş

Servisleri durdurun, eski sürümün paketini kurun ve **aynı sürüme ait** veritabanı, anahtar ve ayar yedeğini birlikte geri koyun. Yeni veritabanını eski sürümle kullanmayın.

### Kaldırma

```powershell
& 'C:\ProgramData\BeRDP\Server\Uninstall\unins000.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
& 'C:\Program Files\BeRDP\Client\unins000.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```

Veritabanı ve ayar yedekleri otomatik silinmez.

## Pilot kabulü

Otomatik testler gerçek bir AD, Grup İlkesi veya hedef makine içermez ([doğrulama kaydı](VALIDATION.md)). Kurum genelinde yaymadan önce şunları deneyin:

1. Üretim verisinin kopyasıyla yükseltme, ardından yedekten geri dönüş.
2. Kendi TLS proxy'niz ve sertifikanızla başka bir bilgisayardan giriş.
3. SSO: şirket ağında ve VPN'de giriş, yalnız grup üyeliğiyle yetkili bir kişi, yetkisiz bir kişi ve çok sayıda gruba üye bir kişi.
4. AD'de grup üyeliğini kaldırınca veya hesabı kapatınca erişimin bittiği.
5. RDP: ilk ve ikinci bağlantı, AD'de parola değişimi, seçtiğiniz Grup İlkesi yöntemi, çoklu ekran ve aygıt yönlendirme.
6. Standart bir Windows kullanıcısının `C:\ProgramData\BeRDP` dizinini okuyamadığı.
7. Uç nokta koruması (EDR/WDAC) açıkken kurulum ve Intune/SCCM ile dağıtım.
