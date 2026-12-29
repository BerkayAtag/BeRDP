# Changelog

## 1.9.0 — 30 Aralık 2026

Giriş ve RDP
- Masaüstü uygulaması açılınca Windows hesabıyla kendiliğinden giriş yapar (Kerberos). Olmazsa kullanıcı adı ve parola formu açılır.
- Domain'e üye sunucu domain'ini bulur ve SSO'yu kendiliğinden açar. Bir AD grubuyla makine veya yönetici yetkisi almış kişiler ilk girişte kaydedilir, tek tek eklenmez.
- Yeni RDP giriş modülü: Grup İlkesi izin veriyorsa Windows oturumu kullanılır. Vermiyorsa parola bir kez sorulur, sunucuda doğrulanır, Windows Kimlik Bilgileri Yöneticisi'nde saklanır ve sonraki bağlantılarda BeRDP tarafından girilir. AD'de değişen eski parola denenmez.
- Makine başına giriş yöntemi seçilebilir: otomatik, parola göndermeden (Remote Credential Guard) veya her seferinde sor.
- Bağlantılar `.rdp` dosyası olmadan açılır. Windows'un Nisan 2026'da eklediği güvenlik sorusu yalnız aygıt veya birincil olmayan ekran seçilince çıkar.
- Domain denetleyicisine kısa süre ulaşılamayınca açık oturumlar kapanmaz. Domain taşımasından kalan, bulunamayan bir AD grubu kişinin girişini engellemez.
- Masaüstü uygulamasının ekranları sadeleşti. Kapanırken görülebilen çökme düzeltildi.

Yönetim konsolu
- Dokuz sayfa yerine üç sayfa: Makineler, Kullanıcılar ve Ayarlar.
- Makine eklemek için tek bir adres alanı var, IP adresini veya bilgisayar adını sunucu tamamlar. Kişiler ve AD grupları aynı aramadan seçilir.
- Kişi başına tek yetki: kullanıcı, görüntüleyici veya yönetici.
- Arama büyük ve küçük harfi, Türkçe karakterleri ayırt etmez: "ömer" veya "omer" yazınca "Ömer" bulunur. Masaüstü uygulamasında da böyledir.
- Belgelenen reverse proxy düzeninde konsol adresi ve CORS ayarı gerekmez.
- Son giriş zamanları yerel saatle doğru gösterilir. "Tarayıcıda aç" yalnız çalışacağı yerde görünür.
- Başka sunucuya taşınan bir kurulumda okunamayan AD bağlantı parolası Ayarlar'da yeniden yazılabilir. 1.8.0'da bu ayarlar açılmıyordu.

Güvenlik
- .NET 10.0.16 ve güncel paketler. Yüksek veya kritik bilinen açığı olan paket ya da eski .NET artık derlemeyi durdurur.
- SSO yalnız Kerberos kabul eder, NTLM reddedilir.
- Yanlış parola denemeleri hesap ve gerçek istemci adresi başına sınırlanır. Giriş hataları hesabın varlığını belli etmez.
- AD grupları yalnız domain ve `sAMAccountName` ile eşleşir. AD kullanıcıları Windows güvenlik kimliğine (SID) bağlanır; yeniden kullanılan bir kullanıcı adı eski yetkileri devralmaz.
- Kayıtlı AD bağlantı parolası başka bir sunucuya, domain'e veya kullanıcıya gönderilmez.
- Şifresiz (HTTP) uzak konsol adresleri kabul edilmez.
- Konsol servisi LocalSystem yerine LocalService ile çalışır. Konsol sıkı CSP ve Trusted Types ile gelir.
- Girişler ve değişiklik istekleri, içerikleri yazılmadan Windows Application olay günlüğüne kaydedilir.
- Oturum anahtarı AD gruplarını taşımaz. Yüzlerce gruba üye kişilerin girişi proxy başlık sınırlarına takılmaz.

Kurulum
- İstemci kurulumunda `/SSO=1|0|auto`. `/SSO` yazılmazsa önceki seçim korunur, ilk kurulumda karar kendiliğinden verilir.
- `Security:AllowedIpAddresses` artık proxy'nin değil kullanıcının adresini denetler. Yükseltmeden önce [kurulum rehberindeki değişiklik tablosunu](docs/INSTALLATION_GUIDE.md#yükseltme-ve-geri-dönüş) okuyun.

## 1.8.0 — 13 Kasım 2026

- Windows kimlik ekranı varsayılan; parola saklama/Credential Manager bağımlılığı kaldırıldı. Yerel BeRDP parolası RDP'ye aktarılmaz.
- İsteğe bağlı Remote Credential Guard, otomatik ağ kalitesi ve kesinti sonrası yeniden bağlantı.
- DNS hedefiyle durum kontrolü, AD girişinde UPN kullanımı, süresi dolan canlı kanalın kapatılması ve giriş iptali düzeltildi.
- GPO ile çakışabilen rdphost kurulum görevi kaldırıldı; eski politika değerleri otomatik değiştirilmez.
- Web/API regresyonları Windows paket kabul iş akışına eklendi. Tanıtım şablonu korundu.


## 1.7.0

Installers
- Click-to-install Server and Client setups in Turkish: no welcome, folder or license pages.
- Server setup asks for the first administrator and creates it after the services start; the password is passed through a process-private environment variable, never a command line, log or file. Existing databases skip the page.
- Finish page and Start menu open the management console; Start menu uninstall shortcuts.
- Red BeRDP logo for setup executables, all application executables and the Programs and Features (appwiz.cpl) entry; Publisher remains Berkay Atağ.
- Client setup validates the server address on its own page; the RDP-target task is available only to silent enterprise deployments.
- Removed unused legacy server firewall parameter validation and an internal domain example.

Security and fixes
- Entitlement-only users no longer receive the names of other users and groups assigned to their machines.
- Active Directory group admin grants now open the management console with full rights, as the Authorization page describes.
- Revoking console access also removes the explicit admin role.
- Local user names are validated and cannot imitate `DOMAIN\user` or `user@domain` identities.
- Console at `http://127.0.0.1:5173` is allowed by the default CORS policy.
- Console: overview counts all users instead of the AD-only filter; confirmation before deleting users, machines, admin groups or revoking console access; filters are cleared on sign-out; theme choice survives blocked browser storage.
- Console network and silent-install pages describe the current TLS proxy and loopback-only services instead of the removed direct ports.
- Client error hints suggest HTTPS server addresses.

Design and documentation
- Theme toggle button, logo and footer (© 2026 Berkay Atağ · BeRDP) in the management console; left-aligned navigation and inline filters.
- New landing page with light and dark themes, light/dark screenshots and direct download links.
- README, installation guide and validation report updated; release workflow publishes any verified tag.

## 1.6.0 — release candidate

- Publisher and assembly company: Berkay Atağ; MIT license.
- .NET 10 runtime and dependency lock files.
- Removed automatic production demo seeding; explicit administrator bootstrap/recovery.
- Quarantined unchanged historical demo credentials on marked legacy databases.
- Loopback-only installed services, remote HTTPS enforcement and private storage ACLs.
- Blocked client credential redirects, cross-host discovery and HTTPS downgrade.
- Revalidated AD group membership and directory domain on authenticated requests.
- Refreshed native launch entitlement immediately before connecting.
- Fixed assigned-only filtering, read-only console navigation and last-admin protection.
- Removed automatic Windows RDP consent suppression; fixed theme subscription lifetimes.
- Per-session single-instance client to prevent overlapping credential cleanup.
- Hardened web headers and preserved configuration during upgrades.
- Consolidated installer build entry points; client builds before embedded server package.
- Added live HTTP/browser checks, screenshots and enterprise deployment documentation.

Older notes in history-release.md are historical and do not describe current defaults.
