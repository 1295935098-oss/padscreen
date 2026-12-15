import java.io.File;
import java.awt.Color;
import java.awt.image.BufferedImage;
import javax.imageio.ImageIO;

/** Synthetic JPEG only. Verify that the rendered display really contains the test signal. */
public class TestPicture {
    public static void main(String[] args) throws Exception {
        if (args.length == 0) {
            BufferedImage image = new BufferedImage(800,480,BufferedImage.TYPE_INT_RGB);
            var g = image.createGraphics();
            g.setColor(new Color(21,111,212));
            g.fillRect(0,0,800,480);
            g.setColor(Color.WHITE);
            g.drawString("PadScreen    /    Android    /    USB verification",40,64);
            g.dispose();
            ImageIO.write(image,"jpg",new File("test-frame.jpg"));
        } else {
            var image = ImageIO.read(new File(args[0]));
            var color = new Color(image.getRGB(image.getWidth()/2, image.getHeight()/2));
            if (Math.abs(color.getRed()-21) > 18 || Math.abs(color.getGreen()-111) > 18 ||
                    Math.abs(color.getBlue()-212) > 18)
                throw new AssertionError("Test JPEG was not displayed: "+color);
        }
    }
}
