import PropTypes from 'prop-types';
import React, { Component } from 'react';
import FieldSet from 'Components/FieldSet';
import Form from 'Components/Form/Form';
import FormGroup from 'Components/Form/FormGroup';
import FormInputGroup from 'Components/Form/FormInputGroup';
import FormLabel from 'Components/Form/FormLabel';
import SpinnerButton from 'Components/Link/SpinnerButton';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import PageContent from 'Components/Page/PageContent';
import PageContentBody from 'Components/Page/PageContentBody';
import { inputTypes } from 'Helpers/Props';
import SettingsToolbarConnector from 'Settings/SettingsToolbarConnector';
import translate from 'Utilities/String/translate';

const logLevelOptions = [
  { key: 'info', value: 'Info' },
  { key: 'debug', value: 'Debug' },
  { key: 'trace', value: 'Trace' }
];

class DevelopmentSettings extends Component {

  //
  // Render

  render() {
    const {
      isFetching,
      error,
      settings,
      hasSettings,
      isTesting,
      testResult,
      onInputChange,
      onSavePress,
      onTestPress,
      ...otherProps
    } = this.props;

    const hardcoverApiKeyFromEnv = settings.hardcoverApiKeyFromEnv ?
      settings.hardcoverApiKeyFromEnv.value :
      false;

    return (
      <PageContent title={translate('Development')}>
        <SettingsToolbarConnector
          {...otherProps}
          onSavePress={onSavePress}
        />

        <PageContentBody>
          {
            isFetching &&
              <LoadingIndicator />
          }

          {
            !isFetching && error &&
              <div>
                Unable to load Development settings
              </div>
          }

          {
            hasSettings && !isFetching && !error &&
              <Form
                id="developmentSettings"
                {...otherProps}
              >
                <FieldSet legend={translate('MetadataProviderSource')}>
                  <FormGroup>
                    <FormLabel>
                      {translate('MetadataSource')}
                    </FormLabel>

                    <FormInputGroup
                      type={inputTypes.TEXT}
                      name="metadataSource"
                      helpText={translate('MetadataSourceHelpText')}
                      helpLink="https://wiki.servarr.com/readarr/settings#metadata"
                      onChange={onInputChange}
                      {...settings.metadataSource}
                    />
                  </FormGroup>

                  <FormGroup>
                    <FormLabel>
                      {translate('HardcoverApiKey')}
                    </FormLabel>

                    <FormInputGroup
                      type={inputTypes.PASSWORD}
                      name="hardcoverApiToken"
                      helpText={translate('HardcoverApiKeyHelpText')}
                      helpTextWarning={
                        hardcoverApiKeyFromEnv ?
                          translate('HardcoverApiKeyEnvHelpText') :
                          null
                      }
                      autoComplete="off"
                      onChange={onInputChange}
                      {...settings.hardcoverApiToken}
                      readOnly={hardcoverApiKeyFromEnv}
                    />
                  </FormGroup>

                  <FormGroup>
                    <FormLabel>
                      {translate('HardcoverTestConnection')}
                    </FormLabel>

                    <div>
                      <SpinnerButton
                        isSpinning={isTesting}
                        onPress={onTestPress}
                      >
                        {translate('Test')}
                      </SpinnerButton>

                      {
                        testResult &&
                          <span>
                            {' '}{testResult.message}
                          </span>
                      }
                    </div>
                  </FormGroup>
                </FieldSet>

                <FieldSet legend={translate('Logging')}>
                  <FormGroup>
                    <FormLabel>
                      {translate('LogRotation')}
                    </FormLabel>

                    <FormInputGroup
                      type={inputTypes.NUMBER}
                      name="logRotate"
                      helpText={translate('LogRotateHelpText')}
                      onChange={onInputChange}
                      {...settings.logRotate}
                    />
                  </FormGroup>

                  <FormGroup>
                    <FormLabel>
                      {translate('ConsoleLogLevel')}
                    </FormLabel>
                    <FormInputGroup
                      type={inputTypes.SELECT}
                      name="consoleLogLevel"
                      values={logLevelOptions}
                      onChange={onInputChange}
                      {...settings.consoleLogLevel}
                    />
                  </FormGroup>

                  <FormGroup>
                    <FormLabel>
                      {translate('LogSQL')}
                    </FormLabel>

                    <FormInputGroup
                      type={inputTypes.CHECK}
                      name="logSql"
                      helpText={translate('LogSqlHelpText')}
                      onChange={onInputChange}
                      {...settings.logSql}
                    />
                  </FormGroup>
                </FieldSet>

                <FieldSet legend={translate('Analytics')}>
                  <FormGroup>
                    <FormLabel>
                      {translate('FilterAnalyticsEvents')}
                    </FormLabel>

                    <FormInputGroup
                      type={inputTypes.CHECK}
                      name="filterSentryEvents"
                      helpText={translate('FilterSentryEventsHelpText')}
                      onChange={onInputChange}
                      {...settings.filterSentryEvents}
                    />
                  </FormGroup>
                </FieldSet>
              </Form>
          }
        </PageContentBody>
      </PageContent>
    );
  }

}

DevelopmentSettings.propTypes = {
  isFetching: PropTypes.bool.isRequired,
  error: PropTypes.object,
  settings: PropTypes.object.isRequired,
  hasSettings: PropTypes.bool.isRequired,
  isTesting: PropTypes.bool.isRequired,
  testResult: PropTypes.object,
  onSavePress: PropTypes.func.isRequired,
  onInputChange: PropTypes.func.isRequired,
  onTestPress: PropTypes.func.isRequired
};

export default DevelopmentSettings;
