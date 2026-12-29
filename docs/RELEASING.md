# Sürüm hazırlığı

## Her sürümde

1. Sürüm numarasını `Directory.Build.props`, `installer/server/BeRdp.Server.iss` ve `installer/client/BeRdp.Client.iss` dosyalarında yükseltin.
2. [`CHANGELOG.md`](../CHANGELOG.md) girdisini, `docs/releases/<tag>.md` sürüm notlarını ve [doğrulama kaydını](VALIDATION.md) yazın. Açık test sınırlarını ve yükseltme notlarını atlamayın.
3. Görünen bir şey değiştiyse görselleri yenileyin:

   ```powershell
   node tests/Screenshots.Web.cjs                                             # konsol
   dotnet run --project tests/BeRdp.Regression -c Release -- pictures docs/ui  # masaüstü uygulaması
   ```

4. Değişikliği `main` dalına alın. Tanıtım sayfası (GitHub Pages, `docs/`) bu adımda yenilenir. **Validate BeRDP** çalışmasının `main` üzerinde başarıyla bitmesini bekleyin.
5. **Publish verified release** iş akışını o çalışmanın `run_id` değeri ve `tag` (ör. `v1.9.0`) ile elle başlatın.

Yayın iş akışı yalnız başarılı bir `main` çalışmasının paketlerini kabul eder. SHA256 özetlerini, iki paketin yayıncısını, sürümünü ve simgesini denetler, sonra sürüm notlarıyla birlikte yayımlar ve sürümü "Latest" yapar. Tanıtım sayfasındaki indirme düğmeleri "Latest" sürümü gösterir. Bir denetim başarısızsa yayın yapılmaz.

Yüksek veya kritik bilinen açığı olan bir paket ya da eski bir .NET çalışma zamanı derlemeyi durdurur. Bu durumda uyarıyı susturmayın, paketi veya SDK'yı güncelleyin.

## Yerel derleme ve imza

`installer/Build-Installers.ps1` paketleri `dist/installers/` altında üretir. `-SkipPublish` eski derleme çıktısını kullanır, yayın için kullanmayın.

Paketler şu an Authenticode imzalı değildir ve depoda sertifika yoktur. Kurulum bilgisindeki yayıncı adı bir imza yerine geçmez. Sertifika edinince exe ve kurulum dosyalarını imzalayın, `SHA256SUMS.txt` dosyasını imzadan sonra yeniden üretin. Sertifikayı veya parolasını depoya koymayın.

## Depo ayarları

- Private vulnerability reporting, `main` için dal koruması ve Dependabot bildirimleri açık olmalıdır.
- Kurulum günlükleri, veritabanı, çalışma zamanı anahtarları ve derlenmiş paketler depoya girmemelidir.
