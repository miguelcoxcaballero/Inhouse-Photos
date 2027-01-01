import { Body, Container, Font, Head, Hr, Html, Preview, Section, Tailwind, Text } from '@react-email/components';
import * as React from 'react';
// @ts-expect-error This preset currently ships without TypeScript declarations.
import tailwindPresetEmail from 'tailwindcss-preset-email';
import { ImmichFooter } from 'src/emails/components/footer.template.js';

interface ImmichLayoutProps {
  children: React.ReactNode;
  preview: string;
}

export const ImmichLayout = ({ children, preview }: ImmichLayoutProps) => (
  <Html>
    <Tailwind
      config={{
        presets: [tailwindPresetEmail],
        theme: {
          extend: {
            colors: {
              // Light Theme
              'immich-primary': '#ED995A',
              'immich-bg': 'white',
              'immich-fg': 'black',
              'immich-gray': '#F6F6F4',
              'immich-footer': '#6A737D',
            },
            fontFamily: {
              sans: ['Overpass', 'sans-serif'],
              mono: ['Overpass Mono', 'monospace'],
            },
          },
        },
      }}
    >
      <Head>
        <Font
          fontFamily="Overpass"
          fallbackFontFamily="sans-serif"
          webFont={{
            url: 'https://fonts.gstatic.com/s/overpass/v13/qFdH35WCmI96Ajtm81GrU9vyww.woff2',
            format: 'woff2',
          }}
          fontWeight={'100 900'}
          fontStyle="normal"
        />
      </Head>
      <Preview>{preview}</Preview>
      <Body className="bg-[#F6F3EF] my-auto mx-auto px-2 font-sans text-base text-gray-800">
        <Container className="my-[40px] mx-auto max-w-[465px]">
          <Section className="my-6 p-12 border border-[#E8DED5] rounded-[24px] bg-white">
            <Section className="flex justify-center mb-12">
              <Text
                style={{ color: '#ED995A', fontSize: '30px', fontWeight: 700, letterSpacing: '-0.04em', margin: 0 }}
              >
                inhouse photos
              </Text>
            </Section>

            {children}
          </Section>

          <Hr className="my-2 text-immich-gray" />

          <ImmichFooter />
        </Container>
      </Body>
    </Tailwind>
  </Html>
);

ImmichLayout.PreviewProps = {
  preview: 'This is the preview shown on some mail clients',
  children: <Text>Email body goes here.</Text>,
} as ImmichLayoutProps;

export default ImmichLayout;
