<p align="center"><img src="docs/assets/berdp-logo.png" alt="BeRDP logosu" width="96" height="96"></p>

<h1 align="center">BeRDP</h1>

<p align="center"><strong>Windows masaüstlerine merkezi, ajan gerektirmeyen erişim.</strong></p>

<p align="center">
  <a href="https://berkayatag.github.io/BeRDP/">Tanıtım sayfası</a> ·
  <a href="https://github.com/BerkayAtag/BeRDP/releases/latest">İndir</a> ·
  <a href="docs/INSTALLATION_GUIDE.md">Kurulum rehberi</a> ·
  <a href="CHANGELOG.md">Değişiklikler</a>
</p>

<p align="center">1.9.0 · Windows x64 · .NET 10 (pakete dahil) · MIT · Berkay Atağ</p>

BeRDP, kurum içindeki RDP makinelerini, kullanıcıları ve Active Directory grup atamalarını tek yerden yönetir. Kullanıcı masaüstü uygulamasına Windows hesabıyla girer ve kendisine atanmış makinelere tek tıkla, yerleşik `mstsc.exe` ile bağlanır. Yöneticiler makineleri ve yetkileri üç sayfalık web konsolundan yönetir. Hedef VM'lere BeRDP ajanı yüklemek gerekmez.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/ui/machines-dark.png">
  <img src="docs/ui/machines.png" alt="BeRDP yönetim konsolu: makineler, bağlanabilen kişi ve AD grupları, erişilebilirlik durumu">
</picture>

## Neler yapar?

- **Windows hesabıyla giriş (SSO):** Domain'e bağlı bilgisayarda uygulama açılır açılmaz Kerberos ile giriş yapar. Sunucu domain'i kendiliğinden bulur; bir AD grubuyla makine atanmış kullanıcılar ilk girişte kaydedilir, tek tek eklenmez.
- **RDP'ye otomatik giriş:** Grup İlkesi izin veriyorsa Windows oturumu kullanılır. Vermiyorsa parola bir kez sorulur, sunucuda doğrulanır, Windows Kimlik Bilgileri Yöneticisi'nde saklanır ve sonraki bağlantılarda BeRDP tarafından girilir. Makine başına Remote Credential Guard veya "her seferinde sor" seçilebilir.
- **Kimliğe bağlı erişim:** Makineleri kişilere veya AD gruplarına atayın; atama her bağlantıdan hemen önce sunucuda yeniden doğrulanır.
- **Sade konsol:** Makineler, Kullanıcılar ve Ayarlar. Kişi başına tek yetki vardır: kullanıcı, görüntüleyici veya yönetici. Yetki değişikliği bir sonraki istekte geçerlidir.
- **Güvenli varsayılanlar:** Varsayılan parola veya demo hesap yok; servisler yalnız loopback dinler, uzak erişim HTTPS ister, anahtarlar DPAPI ile korunur, girişler ve yetki değişiklikleri Windows olay günlüğüne yazılır.
- **Tarayıcıdan RDP (opsiyonel):** Apache Guacamole ile kısa ömürlü, imzalı bağlantı biletleri.

BeRDP bir hypervisor, VM provisioning sistemi veya RDP ağ geçidi değildir. Doğrudan RDP erişimini Windows oturum açma hakları, NLA, GPO ve güvenlik duvarı yönetir; BeRDP atamasının silinmesi açık bir Windows oturumunu sonlandırmaz.

## Ekranlar

| Aydınlık | Karanlık |
|---|---|
| ![Masaüstü uygulaması](docs/ui/client-machines.png) | ![Masaüstü uygulaması, koyu tema](docs/ui/client-machines-dark.png) |
| ![İlk bağlantıda parola](docs/ui/client-password.png) | ![İlk bağlantıda parola, koyu tema](docs/ui/client-password-dark.png) |
| ![Konsolda makine düzenleme](docs/ui/machine-form.png) | ![Konsolda makine düzenleme, koyu tema](docs/ui/machine-form-dark.png) |
| ![Konsolda kullanıcılar](docs/ui/users.png) | ![Konsolda kullanıcılar, koyu tema](docs/ui/users-dark.png) |
| ![Konsolda ayarlar](docs/ui/settings.png) | ![Konsolda ayarlar, koyu tema](docs/ui/settings-dark.png) |
| ![Konsola giriş](docs/ui/login.png) | ![Konsola giriş, koyu tema](docs/ui/login-dark.png) |

Ekranlardaki kişiler, makineler ve gruplar sentetik demo verisidir; kurulum paketlerinde bulunmaz.

## İndirme ve kurulum

[Son sürüm](https://github.com/BerkayAtag/BeRDP/releases/latest) sayfasından `BeRDP.Server.Setup.exe`, `BeRDP.Client.Setup.exe` ve `SHA256SUMS.txt` dosyalarını indirin. Her iki paket de tıkla-kur şeklindedir ve .NET kurulumu gerektirmez. Programlar ve Özellikler (`appwiz.cpl`) listesinde yayıncı **Berkay Atağ**, simge kırmızı BeRDP logosudur.

1. **Sunucu:** `BeRDP.Server.Setup.exe` dosyasını çift tıklayın. Sihirbaz ilk yönetici kullanıcı adı ve parolasını sorar (en az 14 karakter); *Kur* dedikten sonra servisler kurulur ve yönetim konsolu `http://localhost:5173` adresinde açılır.
2. **Erişim:** Konsolda makinenin adresini yazın, bağlanacak kişileri veya AD gruplarını seçin. Kurumsal kullanım için servisleri kurum sertifikanızla bir TLS reverse proxy arkasında yayınlayın ([kurulum rehberi](docs/INSTALLATION_GUIDE.md)).
3. **İstemci:** `BeRDP.Client.Setup.exe` sunucu adresini sorar. Toplu dağıtım için:

```powershell
.\BeRDP.Client.Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /BACKENDURL="https://berdp.example.test/api"
```

Windows hesabıyla giriş kendiliğinden açılır; istenmiyorsa `/SSO=0` ekleyin. RDP'de parolanın hiç sorulmaması için gereken Grup İlkesi (GPO) ayarları [kurulum rehberindedir](docs/INSTALLATION_GUIDE.md#sorusuz-rdp-girişi-ve-gpo).

Paketler Authenticode ile imzalı değildir; SmartScreen uyarısında "Ek bilgi → Yine de çalıştır" seçilir. Doğrulanmış yayıncı için Berkay Atağ kimliğiyle eşleşen güvenilir bir kod imzalama sertifikası gerekir. Gerçek AD/Kerberos, kurum TLS proxy'si, hedef VM ve eski sürümden yükseltme kabul testleri kurumun pilot ortamında tamamlanmalıdır.

## Mimari

```mermaid
flowchart LR
  A[Web konsolu] -->|HTTPS| P[TLS reverse proxy]
  C[Windows istemcisi] -->|HTTPS, Kerberos SSO| P
  P -->|Loopback| B[ASP.NET Core API]
  B --> D[(SQLite + korunan anahtarlar)]
  B --> AD[Active Directory]
  C -->|Windows mstsc / NLA| VM[Hedef Windows VM]
  A -->|Opsiyonel HTTPS| G[Guacamole]
  G -->|RDP| VM
```

| Bileşen | Konum | Görev |
|---|---|---|
| API | `src/BeRdp.Backend` | JWT, AD, yetki, SQLite, SignalR |
| Portal | `src/BeRdp.AdminConsole` | Statik JS/CSS yönetim arayüzü |
| İstemci | `src/BeRdp.Client` | WPF, Windows hesabıyla giriş, RDP giriş modülü |
| Servis kurulumu | `src/BeRdp.ServiceSetup` | Servisler, özel dizin ACL'leri, yapılandırma |
| Paketleme | `installer`, `branding` | Inno Setup, logo ve temiz derleme |

## Geliştirme ve doğrulama

Windows x64, .NET 10 SDK ve paketleme için Inno Setup 6 gerekir. SDK seçimi `global.json`, bağımlılıklar `packages.lock.json` dosyalarıyla izlenir.

```powershell
dotnet run --project tests/BeRdp.Regression -c Release
dotnet run --project src/BeRdp.ServiceSetup -c Release -- --self-test
powershell -NoProfile -File installer/Build-Installers.ps1
```

Gerçek HTTP/tarayıcı testi ve ekran görüntüsü üretimi: [tests/README.md](tests/README.md). Her `main` değişikliği GitHub'ın temiz Windows çalıştırıcısında kurulur, appwiz Publisher/simge kaydı, servis sağlığı, ilk yönetici oluşturma, yeniden kurulum ve kaldırma doğrulanır. Ayrıntılı sonuç ve sınırlar: [doğrulama raporu](docs/VALIDATION.md).

## Belgeler

- [Kurulum, yükseltme ve TLS](docs/INSTALLATION_GUIDE.md)
- [İlk yönetici ve parola kurtarma](docs/Admin-Credentials.md)
- [Ağ sınırları](docs/Firewall.md) · [API](docs/Api.md)
- [Güvenlik düzeltmeleri ve kalan kabul testleri](docs/SECURITY-REVIEW.md)
- [Yol haritası](docs/ROADMAP.md) · [Sürüm hazırlığı](docs/RELEASING.md)
- [Güvenlik bildirimi](SECURITY.md) · [Katkı](CONTRIBUTING.md)

## Lisans

[MIT](LICENSE). Üçüncü taraf bileşenler kendi lisanslarına tabidir ([envanter](docs/THIRD-PARTY.md)).

<p align="center">© 2026 Berkay Atağ · BeRDP</p>
