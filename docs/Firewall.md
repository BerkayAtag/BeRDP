# Ağ sınırları

| Kaynak → hedef | Port | Amaç |
|---|---|---|
| Kullanıcı bilgisayarları ve tarayıcılar → TLS proxy | TCP 443 | BeRDP API ve konsol |
| Kullanıcı bilgisayarları → atanmış makineler | TCP ve UDP 3389 veya makinenin portu | RDP |
| Kullanıcı bilgisayarları → domain denetleyicisi | TCP/UDP 88 ve DNS 53 | Windows hesabıyla giriş ve RDP için Kerberos bileti |
| BeRDP sunucusu → makineler | TCP 3389 veya makinenin portu | Konsoldaki "Erişilebilir" durumu |
| BeRDP sunucusu → domain denetleyicisi | 53, 88, 389, 3268, 135, 49152–65535 | Kullanıcı ve grup sorguları, parola doğrulama |
| Proxy → API ve konsol, aynı sunucuda | Loopback TCP 5001 ve 5173 | Yerel HTTP aktarımı |
| Tarayıcı → Guacamole (isteğe bağlı) | TCP 443 | Tarayıcıdan RDP |
| Guacamole → makineler (isteğe bağlı) | TCP 3389 | RDP aktarımı |

- 5001 ve 5173 portlarını ağa açmayın. Servisler zaten yalnız loopback dinler.
- Durum denetimine izin vermezseniz makineler konsolda ve uygulamada "Erişilemiyor" görünür. Bağlanmak yine mümkündür.
- AD port listesini kurumunuzun topolojisine göre daraltın, geniş `Any` kuralları oluşturmayın.
- TLS, HSTS ve varsa WAF proxy'dedir. BeRDP giriş denemelerini gerçek istemci adresine göre kendisi sınırlar; proxy bu adresi [`X-Forwarded-For` ile iletmelidir](INSTALLATION_GUIDE.md#başka-bir-proxy-ile).

BeRDP'deki atama Windows oturum açma hakkının yerine geçmez. NLA, "Remote Desktop Users" üyeliği, Grup İlkesi, RD Gateway kuralları ve ağ bölümlemesi ayrıca yönetilmelidir. Atama kaldırılınca açık RDP oturumu kapanmaz.
