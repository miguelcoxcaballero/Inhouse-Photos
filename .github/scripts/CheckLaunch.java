import java.awt.image.BufferedImage;
import java.io.File;
import javax.imageio.ImageIO;

// Android status icons and the navigation pill do not count as app content.
class CheckLaunch {
    public static void main(String[] screenshots) throws Exception {
        for (String name : screenshots) {
            File file = new File(name);
            BufferedImage screen = ImageIO.read(file);
            if (screen == null || screen.getWidth() < 320 || screen.getHeight() < 480) {
                throw new IllegalStateException("Invalid device screenshot");
            }
            int samples = 0, bright = 0, dark = 0;
            int low = 255, high = 0;
            for (int y = screen.getHeight() / 10; y < screen.getHeight() * 9 / 10; y += 3) {
                for (int x = 4; x < screen.getWidth() - 4; x += 3) {
                    int rgb = screen.getRGB(x, y);
                    int intensity = (((rgb >> 16) & 255) + ((rgb >> 8) & 255) + (rgb & 255)) / 3;
                    low = Math.min(low, intensity);
                    high = Math.max(high, intensity);
                    if (intensity >= 40) bright++;
                    if (intensity < 215) dark++;
                    samples++;
                }
            }
            boolean blank = high - low < 12 || bright < samples / 1000 || dark < samples / 1000;
            System.out.printf("%s screen contrast %d..%d, %s%n", file.getName(), low, high, blank ? "blank" : "painted");
            // The previous build and the very first screenshot are baselines.
            if (blank && !file.getName().startsWith("previous-") && file.getName().endsWith("-visible.png")) {
                throw new IllegalStateException("No content in the app after launch");
            }
        }
    }
}
