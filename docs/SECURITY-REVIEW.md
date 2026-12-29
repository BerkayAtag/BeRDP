# Güvenlik incelemesi ve düzeltme kaydı

Bu belge kaynak kod incelemelerinde bulunan sorunları, düzeltmelerini ve nasıl doğrulandıklarını kaydeder. Bağımsız bir sızma testi veya sertifika değildir. Yeni bir açık bulursanız [özel bildirim yolunu](../SECURITY.md) kullanın.

## 1.9.0

1.8.0 kodu, kurulum programları ve bağımlılıkları yeniden incelendi. Aşağıdakiler 1.8.0 ve öncesini etkiler, düzeltmeleri 1.9.0'dadır. Yeni canlı güvenlik kontrolleri 1.8.0'a karşı da çalıştırıldı ve orada başarısız oldu.

| Bulgu | Düzeltme | Doğrulama |
|---|---|---|
| Paketler eski bir .NET sürümü taşıyordu, bir bağımlılıkta (`Microsoft.Bcl.Cryptography` 10.0.2) yüksek önemli bilinen açık vardı | .NET 10.0.16 ve güncel paketler. Yüksek veya kritik açığı olan paket ya da eski çalışma zamanı derlemeyi durdurur | NuGet açık taraması, paket derlemesi |
| SSO açıldığında NTLM de kabul ediliyordu. NTLM yanıtı ele geçirilip başka bir sunucuya aktarılabilir | Yalnız Kerberos. Her istek tek biletle doğrulanır, kimlik bağlantıda saklanmaz. Masaüstü uygulaması bileti yalnız sunucunun kendi adına gönderir, NTLM yanıtı üretmez | Regresyon ve canlı test. Gerçek Kerberos pilotta |
| Giriş sınırı yalnız bağlantı adresine bakıyordu. Proxy arkasında bu adres herkes için aynıdır ve hesap başına sınır yoktu | Hesap ve gerçek istemci adresi başına sınır. `X-Forwarded-For` yalnız aynı sunucudaki proxy'den kabul edilir. RDP parolası denetimi ve parola değişikliği de aynı sınıra girer | Regresyon ve canlı test, Caddy ve nginx denemesi |
| Giriş hatası hesabın varlığını veya dizin ayrıntısını gösterebiliyordu | Bütün yanlış girişlere aynı yanıt ve benzer süre. Ayrıntı yalnız sunucu günlüğündedir | Regresyon testi |
| AD grupları görünen adlarıyla da eşleşiyordu. Bu ad benzersiz olmadığı için aynı adla açılan başka bir grup yetki kazanabilirdi | Grup yalnız domain ve `sAMAccountName` ile eşleşir | Regresyon testi. Gerçek AD pilotta |
| AD kullanıcıları adlarıyla tutuluyordu. Ayrılan birinin kullanıcı adı yeni bir kişiye verilince atamalar da ona geçerdi | Hesap Windows güvenlik kimliğine (SID) bağlanır. Adı değişen kişi hesabını korur, yeni kişi eski hesabı devralmaz | Regresyon testi |
| AD ayarında sunucu değiştirilince kayıtlı bağlantı parolası yeni sunucuya gönderiliyordu | Domain, LDAP sunucusu veya kullanıcı değişince parola yeniden istenir | Regresyon testi |
| Uzak `http://` konsol adreslerine izin verilebiliyordu | Yalnız HTTPS ve sunucunun kendisi kabul edilir, kurulum eski kayıtları temizler | Regresyon, canlı ve kurulum testi |
| Oturum anahtarı canlı bildirim adresinin içinde de kabul ediliyordu, imza algoritması sabit değildi | Anahtar yalnız başlıkta kabul edilir, algoritma sabittir. Süresi dolan anahtarın açık bağlantısı kapanır | Canlı test |
| Oturum anahtarı kişinin bütün AD gruplarını taşıyordu | Anahtarda grup adı yoktur, gruplar her istekte AD'den okunur | Regresyon testi |
| Kimin neyi değiştirdiği kaydedilmiyordu | Girişler ve değişiklik istekleri içerikleri olmadan Windows olay günlüğüne yazılır | Regresyon testi, proxy denemesi |
| Konsol servisi LocalSystem ile çalışıyordu | LocalService | Windows kurulum testi |
| İstemci kurulum dosyası kurulum dizininin dışında da aranıyordu | Yalnız sunucuyla kurulan dosya sunulur | Regresyon testi |
| Konsolun içerik ilkesi (CSP) her HTTPS adresine bağlantıya ve satır içi stile izin veriyordu | Yalnız kendi API adresi, satır içi kod ve stil yok, Trusted Types zorunlu | Canlı test |
| İstek boyutu için özel bir sınır yoktu | 1 MB üstü reddedilir | Canlı test |

RDP giriş modülü için alınan kararlar:

- Parola yalnız kullanıcının kendi Windows Kimlik Bilgileri Yöneticisi'nde saklanır. Sunucuya yalnız AD'ye karşı doğrulamak için gider, orada saklanmaz ve günlüğe yazılmaz.
- Uzak Masaüstü'ne verilen geçici kayıt bağlantı bitince silinir. Çökmeden kalan kayıt bir sonraki açılışta temizlenir.
- AD'de değişmiş parola denenmez, bu yüzden otomatik giriş hesabı kilitlemez.
- Uygulama Windows'un RDP ilkelerini yalnız okur. Güvenlik sorusunu veya sertifika denetimini kapatmaz.

## 1.7.0

| Bulgu | Düzeltme | Doğrulama |
|---|---|---|
| Yalnız masaüstü kullanıcıları `/machines` yanıtında diğer atanmış kişi/grup adlarını görebiliyordu | Konsol yetkisi olmayan kullanıcılara atama ayrıntıları gönderilmez | Regresyon testi |
| AD grup yönetici yetkisi konsol girişini sağlamıyordu; konsol erişimi kaldırılınca açık yönetici rolü kalabiliyordu | Grup yetkisi konsol yöneticisi sayılır; erişim kaldırma rolü de kaldırır; açıkça kapatılmış yerel konsol erişimi yeniden açılmaz | Regresyon testi |
| Yerel kullanıcı adı `DOMAIN\kullanıcı` / `kullanıcı@domain` biçimini taklit edebiliyordu | Yerel adlar `[a-z0-9._-]` ile sınırlandı | Regresyon testi |
| İlk yönetici için komut satırı gerekiyordu | Setup sihirbazı parolayı yalnız alt sürecin ortam değişkeniyle iletir; süreç değeri okuyunca siler | Regresyon + temiz Windows kurulum testi |

## İlk tarama

İlk kaynak kod taraması altı bulgu (3 yüksek, 3 orta) belirledi. Tablo sonradan yapılan düzeltmeleri kaydeder, mühürlenmiş ilk tarama raporunu değiştirmez.

| Bulgu | Kaynak düzeltmesi | Doğrulama / kalan sınır |
|---|---|---|
| Bilinen yönetici/demo hesapları | Üretim seeder kaldırıldı; bootstrap ve legacy quarantine | Boş DB, eski parola iptali ve kurtarma regresyonu; gerçek eski müşteri DB'si pilotu gerekli |
| Uzak HTTP ile kimlik aktarımı | Kurulum loopback; uzak client/API HTTP reddi | API ve URL testleri; kurum TLS proxy kabulü gerekli |
| Anahtar/DB dosyalarının miras ACL erişimi | Özel storage ACL: SYSTEM, Administrators, servis kimliği | Kaynak incelemesi ve yapılandırma testi; standart Windows kullanıcı erişim testi pilotta |
| Yabancı domain/SAM karışması | Yapılandırılmış domain doğrulaması; tam principal çözümleme | Login matris testleri; gerçek çok-domain AD kabulü gerekli |
| JWT içindeki eski AD grupları | Her doğrulanmış istekte güncel AD grup sorgusu, hata halinde erişim reddi | Sahte dizinle grup yenileme/iptal ve hata halinde ret regresyonları; canlı AD grup iptali ve yük ölçümü pilotta |
| Portal keşfinde HTTPS düşürme | HTTPS ve aynı-host kısıtı, HTTP redirect kapalı | URL regresyonları |

Ek düzeltmeler: native bağlantı öncesi atama yenileme, son yönetici koruması, konsol yetki kontrolü, Windows RDP izin politikalarını koruma, tema event aboneliği temizliği, aynı Windows oturumunda tek istemci, CSP ve güvenlik başlıkları.

## Güven sınırları

- Sunucunun yerel yöneticileri, veritabanı, koruma anahtarları ve API servisinin hesabı güvenilir kabul edilir. API servisi varsayılan olarak LocalSystem ile çalışır; en az yetkili bir hesaba geçirebilirsiniz.
- Konsolda **görüntüleyici** bütün envanteri salt okunur görür. Bağlantı yalnız kişiye atanmış makineler içindir, yönetici için de böyledir.
- AD grupları her istekte sorgulanır ve önbelleğe alınmaz. Performans için önbellek eklenirse yetki kaldırmanın gecikmesi açıkça belgelenmelidir.
- Hatırlanan RDP parolasını Windows kullanıcının hesabına bağlı olarak şifreler, ama aynı hesapla çalışan programlar okuyabilir. Bunu istemeyen kurumlar Remote Credential Guard kullanabilir; kullanıcı da "Bu bilgisayarda hatırla" seçimini kaldırabilir.
- BeRDP doğrudan `mstsc` ile yapılan bağlantıyı engelleyemez. Windows hakları, Grup İlkesi ve ağ kuralları ayrıca gereklidir.
- Atama kaldırılınca açık RDP oturumu kapanmaz.
- SSO, servis izinleri, EDR/WDAC, NLA ve kurum proxy'si gerçek ortamda denenmeden her kurumda çalıştığı söylenemez. Pilotta denenecekler [kurulum rehberindedir](INSTALLATION_GUIDE.md#pilot-kabulü).
