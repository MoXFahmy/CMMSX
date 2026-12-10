package com.fourcsystems.cmms;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

public class OriginsTest {

    private static final String APP = "https://cmx.works/tech/";

    @Test
    public void pagesOfTheCloudAppAreTheApp() {
        assertTrue(Origins.sameOrigin("https://cmx.works/work-orders/1", APP));
        assertTrue(Origins.sameOrigin("https://CMX.Works:443/", APP));
    }

    @Test
    public void otherSitesAndLookAlikesAreNot() {
        assertFalse(Origins.sameOrigin("https://example.com/", APP));
        assertFalse(Origins.sameOrigin("http://cmx.works/", APP));
        assertFalse(Origins.sameOrigin("https://cmx.works.evil.test/", APP));
        assertFalse(Origins.sameOrigin("https://cmx.works:8443/", APP));
        assertFalse(Origins.sameOrigin(null, APP));
        assertFalse(Origins.sameOrigin("not a url", APP));
    }
}
